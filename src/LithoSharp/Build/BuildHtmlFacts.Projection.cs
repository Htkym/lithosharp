using ParsedHtmlText = global::LithoSharp.HtmlParsing.HtmlText;
using System.Text;
using LithoSharp.HtmlParsing;
using LithoSharp.Quality;
using LithoSharp.Search;
using LithoSharp.Internal;

namespace LithoSharp.Build;

internal sealed partial class BuildHtmlFacts
{
    private async Task<(HtmlConsumerFacts Facts, bool NewParse)> GetProjectionAsync(string source,
        CancellationToken consumerCancellation, HtmlTreeOptions? options, bool search)
    {
        ArgumentNullException.ThrowIfNull(source);
        consumerCancellation.ThrowIfCancellationRequested();
        Task<HtmlConsumerFacts> flight;
        bool added;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            lifetimeToken.ThrowIfCancellationRequested();
            if (closed || (search && qualityPhase))
                throw new InvalidOperationException("The requested HTML consumer phase has finished; reparsing is not permitted.");
            if (!search && !qualityRequired)
                throw new InvalidOperationException("This build has no Quality consumer.");
            var snapshot = SnapshotOptions(options ?? new());
            var key = new Key(source, Profile(snapshot)); // Raw ordinal UTF-16 equality, not hash-only identity.
            consumerCancellation.ThrowIfCancellationRequested();
            lifetimeToken.ThrowIfCancellationRequested();
            added = !entries.TryGetValue(key, out flight!);
            if (added)
            {
                retainedBytes += 1024L + 2L * source.Length + 2L * key.Profile.Length;
                var captureSearch = !qualityPhase;
                flight = Task.Run(() => ParseAsync(key, snapshot, captureSearch));
                entries.Add(key, flight);
            }
            else
                reuseCount++;
        }
        var facts = await flight.WaitAsync(consumerCancellation).ConfigureAwait(false);
        consumerCancellation.ThrowIfCancellationRequested();
        lifetimeToken.ThrowIfCancellationRequested();
        return (facts.ForConsumer(consumerCancellation, lifetimeToken), added);
    }

    private async Task<HtmlConsumerFacts> ParseAsync(Key key, HtmlTreeOptions options, bool captureSearch)
    {
        await parser.WaitAsync(lifetimeToken).ConfigureAwait(false);
        try
        {
            return ParseAndProject(key, options, captureSearch);
        }
        finally
        {
            parser.Release();
        }
    }

    private HtmlConsumerFacts ParseAndProject(Key key, HtmlTreeOptions options, bool captureSearch)
    {
        lifetimeToken.ThrowIfCancellationRequested();
        lock (gate)
            parseCount++;
        HtmlFacts parsed;
        HtmlRawAttributeFacts? raw = null;
        if (RequiresQualityRaw || (captureSearch && (rawDemand & HtmlRawFactsDemand.Search) != 0))
        {
            var captured = HtmlFacts.ParseWithRawAttributes(key.Source, lifetimeToken, options,
                includeSearchMaterials: captureSearch && (rawDemand & HtmlRawFactsDemand.Search) != 0);
            parsed = captured.Facts;
            raw = captured.RawAttributes;
            raw.RequireComplete();
        }
        else
            parsed = HtmlFacts.Parse(key.Source, lifetimeToken, options);
        var projection = HtmlConsumerFacts.Capture(parsed, captureSearch, qualityRequired, lifetimeToken, raw);
        lock (gate)
            retainedBytes += projection.RetentionCharge;
        return projection; // No tree, line-start array or cancellation token enters the retained value.
    }

    internal async Task BeginQualityAsync()
    {
        Task<HtmlConsumerFacts>[] flights;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (closed || !qualityRequired)
                throw new InvalidOperationException("There is no pending Quality phase.");
            qualityPhase = true;
            flights = entries.Values.ToArray();
        }
        await ObserveAsync(flights).ConfigureAwait(false);
        lifetimeToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            foreach (var key in entries.Keys.ToArray())
            {
                var flight = entries[key];
                if (!flight.IsCompletedSuccessfully)
                    continue; // Faults remain terminal faults, not empty facts.
                var compact = flight.Result.QualityOnly(keepRaw: RequiresQualityRaw);
                retainedBytes -= flight.Result.RetentionCharge - compact.RetentionCharge;
                entries[key] = Task.FromResult(compact);
            }
        }
    }

    internal async Task ReleaseAsync()
    {
        Task<HtmlConsumerFacts>[] flights;
        lock (gate)
        {
            closed = true;
            flights = entries.Values.ToArray();
        }
        await ObserveAsync(flights).ConfigureAwait(false);
        lock (gate)
        {
            entries.Clear();
            retainedBytes = 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        lifetime.Cancel();
        await ReleaseAsync().ConfigureAwait(false);
        parser.Dispose();
        lifetime.Dispose();
    }

    private static async Task ObserveAsync(Task<HtmlConsumerFacts>[] flights)
    {
        try
        {
            await Task.WhenAll(flights).ConfigureAwait(false);
        }
        catch { /* Observe failed/canceled flights. Their consumers still receive the original failure. */ }
    }

    private static HtmlTreeOptions SnapshotOptions(HtmlTreeOptions options)
    {
        if (options.Fragment is not { } fragment)
            return options;
        return options with
        {
            Fragment = fragment with
            {
                Attributes = Array.AsReadOnly((fragment.Attributes ?? []).Select(attribute => new HtmlAttribute(
                    Freeze(attribute.Name), Freeze(attribute.Value))).ToArray())
            }
        };
        static ParsedHtmlText Freeze(ParsedHtmlText text) => text with { Segments = Array.AsReadOnly(text.Segments.ToArray()) };
    }

    private string Profile(HtmlTreeOptions options)
    {
        var identity = new StringBuilder("external-html/1;default-limits/1;").Append(options.Scripting ? '1' : '0');
        if (options.Fragment is not { } context)
            return identity.Append(";document").ToString();
        identity.Append(";fragment;");
        Text(context.Name);
        Text(context.Namespace);
        Number((int)context.OwnerDocumentMode);
        Number(context.HasExternalFormAncestor ? 1 : 0);
        Number(context.Attributes!.Count);
        foreach (var attribute in context.Attributes)
        {
            Mapped(attribute.Name);
            Mapped(attribute.Value);
        }
        return identity.ToString();
        void Text(string value)
        {
            Number(value.Length);
            identity.Append(value);
        }
        void Number(int value) => identity.Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(':');
        void Mapped(ParsedHtmlText text)
        {
            Text(text.Value);
            Number(text.Source.Start);
            Number(text.Source.Length);
            Number(text.Segments.Count);
            foreach (var segment in text.Segments)
            {
                lifetimeToken.ThrowIfCancellationRequested();
                Number(segment.ValueStart);
                Number(segment.ValueLength);
                Number(segment.Source.Start);
                Number(segment.Source.Length);
            }
        }
    }

    private sealed record Key(string Source, string Profile);
}
