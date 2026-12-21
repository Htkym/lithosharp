using ParsedHtmlText = global::LithoSharp.HtmlParsing.HtmlText;
using System.Text;
using LithoSharp.HtmlParsing;
using LithoSharp.Quality;
using LithoSharp.Search;
using LithoSharp.Internal;

namespace LithoSharp.Build;

internal sealed class HtmlConsumerFacts
{
    private readonly SearchProjection? search;
    private readonly QualityProjection? quality;
    private readonly HtmlRawAttributeFacts? raw;
    private readonly CancellationToken consumerCancellation;
    private readonly CancellationToken scopeCancellation;

    private HtmlConsumerFacts(SearchProjection? search, QualityProjection? quality,
        CancellationToken consumer = default, CancellationToken scope = default, HtmlRawAttributeFacts? raw = null)
    {
        this.search = search;
        this.quality = quality;
        this.raw = raw;
        consumerCancellation = consumer;
        scopeCancellation = scope;
    }

    internal static HtmlConsumerFacts Parse(string source, CancellationToken token) =>
        Capture(HtmlFacts.Parse(source, token), true, false, token).ForConsumer(token);

    internal static HtmlConsumerFacts Capture(HtmlFacts parsed, bool includeSearch, bool includeQuality, CancellationToken token,
        HtmlRawAttributeFacts? raw = null)
    {
        var source = raw?.Materials?.Search;
        IReadOnlyList<SearchSection>? sections = source is null ? null : Array.AsReadOnly(source.Sections.Select(section =>
            new SearchSection(section.Heading.SearchTitle.Value, section.Heading.Anchor!, section.Body.Value)).ToArray());
        var search = includeSearch ? new SearchProjection(source?.Body.Value ?? parsed.BodyText,
            source?.IndexText.Value ?? parsed.SearchText, sections ?? parsed.SearchSections(), source) : null;
        var quality = includeQuality ? QualityProjection.Freeze(QualityHtmlFacts.From(parsed, token)) : null;
        token.ThrowIfCancellationRequested();
        return new(search, quality, raw: raw);
    }

    internal HtmlConsumerFacts ForConsumer(CancellationToken consumer, CancellationToken scope = default) => new(search, quality, consumer, scope, raw);
    internal HtmlConsumerFacts QualityOnly(bool keepRaw = false) => new(null, quality, raw: keepRaw ? raw?.WithoutSearchMaterials() : null);
    internal HtmlRawAttributeFacts RawAttributes
    {
        get
        {
            Check();
            return raw ?? throw new InvalidOperationException("Raw attributes were not requested for this phase.");
        }
    }
    internal string BodyText
    {
        get
        {
            Check();
            return RequiredSearch.Body;
        }
    }
    internal string SearchText
    {
        get
        {
            Check();
            return RequiredSearch.Text;
        }
    }
    internal IReadOnlyList<SearchSection> SearchSections()
    {
        Check();
        return RequiredSearch.Sections;
    }
    internal HtmlSearchSourceSnapshot? SearchSource
    {
        get
        {
            Check();
            return RequiredSearch.Source;
        }
    }
    internal HtmlFactsProjectionCoverage SearchSourceCoverage
    {
        get
        {
            Check();
            var source = RequiredSearch.Source;
            if (source is null)
                return new(HtmlFactsProjection.Search, HtmlFactsCoverageStatus.NotRequested, []);
            return source.Coverage;
        }
    }

    private SearchProjection RequiredSearch => search ?? throw new InvalidOperationException("Search projections were not requested in this phase.");
    internal QualityHtmlFacts ToQuality()
    {
        Check();
        var source = quality ?? throw new InvalidOperationException("Quality was not part of this consumer plan.");
        var elements = new QualityHtmlElement[source.Elements.Count];
        for (var i = 0; i < elements.Length; i++)
        {
            Check();
            var element = source.Elements[i];
            elements[i] = new(element.Name, element.Attributes.ToArray(), element.Line, element.Column, element.StyleText);
        }
        Check();
        return new(source.Title, source.BaseHref, source.Anchors.ToArray(), elements);
    }

    private void Check()
    {
        consumerCancellation.ThrowIfCancellationRequested();
        scopeCancellation.ThrowIfCancellationRequested();
    }
    internal long RetentionCharge => 256L + (search?.Charge ?? 0) + (quality?.Charge ?? 0) + (raw?.RetentionCharge ?? 0);

    private sealed record SearchProjection(string Body, string Text, IReadOnlyList<SearchSection> Sections, HtmlSearchSourceSnapshot? Source = null)
    {
        internal long Charge => 128L + 2L * (Body.Length + (long)Text.Length)
            + Sections.Sum(section => 64L + 2L * (section.Title.Length + (long)section.Anchor.Length + section.Body.Length));
    }
    private sealed record Element(string Name, IReadOnlyList<QualityHtmlAttribute> Attributes, int? Line, int? Column, string? StyleText);
    private sealed record QualityProjection(string Title, string? BaseHref, IReadOnlyList<string> Anchors, IReadOnlyList<Element> Elements)
    {
        internal static QualityProjection Freeze(QualityHtmlFacts facts) => new(facts.Title, facts.BaseHref,
            Array.AsReadOnly(facts.Anchors), Array.AsReadOnly(facts.Elements.Select(element => new Element(element.Name,
                Array.AsReadOnly(element.Attributes), element.Line, element.Column, element.StyleText)).ToArray()));
        internal long Charge => 128L + 2L * (Title.Length + (long)(BaseHref?.Length ?? 0))
            + Anchors.Sum(anchor => 32L + 2L * anchor.Length)
            + Elements.Sum(element => 128L + 2L * (element.Name.Length + (long)(element.StyleText?.Length ?? 0))
                + element.Attributes.Sum(attribute => 64L + 2L * (attribute.Name.Length + (long)(attribute.Namespace?.Length ?? 0) + attribute.Value.Length)));
    }
}
