using LithoSharp.HtmlParsing;

namespace LithoSharp.Tests;

public sealed partial class ExternalHtmlTests
{
    [Test]
    public async Task FragmentTextAndTemplateContexts_DoNotConsumeAnAppropriateEndTagOrHideReturnedRoots()
    {
        foreach (var (name, raw, expected) in new[]
        {
            ("textarea", "\n&amp;</textarea><p>X", "\n&</textarea><p>X"),
            ("title", "&lt;x&gt;</title><b>X", "<x></title><b>X"),
            ("style", "&amp;</style><p>X", "&amp;</style><p>X"),
            ("script", "<!--<script>Y</script>--></script><p>X", "<!--<script>Y</script>--></script><p>X")
        })
        {
            var tree = Parse(raw, new(Fragment: new(name)));
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await Assert.That(tree.Elements().Count()).IsEqualTo(0);
            await Assert.That(tree.TextContent(tree.Root)).IsEqualTo(expected);
            await CheckLinksAndSpans(tree, raw.Length);
        }
        var template = Parse("<p id='returned'>R</p><template><b>Hidden</b></template>", new(Fragment: new("template")));
        await Assert.That(template.Nodes[template.Root].TemplateContent is null).IsTrue();
        await Assert.That(ById(template, "returned").Name).IsEqualTo("p");
        await Assert.That(template.TextContent(template.Root)).IsEqualTo("R");
        await Assert.That(template.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
    }

    [Test]
    public async Task LegacyDoctypeModes_KeepMissingEmptyAndNonemptySystemsDistinct()
    {
        foreach (var family in new[] { "Frameset", "Transitional" })
            foreach (var (system, expected) in new[]
            {
                ("", HtmlDocumentMode.Quirks),
                (" ''", HtmlDocumentMode.Quirks),
                (" 'legacy.dtd'", HtmlDocumentMode.LimitedQuirks),
                (" ' '", HtmlDocumentMode.LimitedQuirks)
            })
            {
                var tree = Parse($"<!doctype html PUBLIC '-//W3C//DTD HTML 4.01 {family}//EN'{system}><p>X");
                await Assert.That(tree.DocumentMode).IsEqualTo(expected);
                await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
                await Assert.That(tree.Diagnostics.Any(d => d.IncompleteCoverage)).IsFalse();
            }

        foreach (var (raw, expected) in new[]
        {
            ("<!doctype hTmL>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html SYSTEM 'about:legacy-compat'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC ''>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC '-//Example//DTD Unlisted//EN'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC '-//W3C//DTD HTML 4.01//EN'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC '-//W3C//DTD XHTML 1.0 Frameset//EN'>", HtmlDocumentMode.LimitedQuirks),
            ("<!doctype svg PUBLIC '-//W3C//DTD XHTML 1.0 Transitional//EN' 'legacy.dtd'>", HtmlDocumentMode.Quirks),
            ("<!doctype html PUBLIC '-//W3C//DTD XHTML 1.0 Transitional//EN>", HtmlDocumentMode.Quirks)
        })
        {
            var tree = Parse(raw + "<p>X");
            await Assert.That(tree.DocumentMode).IsEqualTo(expected);
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        }
    }

    [Test]
    public async Task LegacyDoctypeMatching_UsesAsciiCaseAndRespectsExactVersusPrefixRules()
    {
        foreach (var (doctype, expected) in new[]
        {
            ("<!doctype html PUBLIC 'hTmL'>", HtmlDocumentMode.Quirks),
            ("<!doctype html PUBLIC 'HTMLx'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC '-//w3c//dtd html 3.2//custom'>", HtmlDocumentMode.Quirks),
            ("<!doctype html PUBLIC '-//W3C//DTD HTML 3.2/'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC ' -//W3C//DTD HTML 3.2//EN'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html PUBLIC '-//w3c//dtd xhtml 1.0 transitional//custom'>", HtmlDocumentMode.LimitedQuirks),
            ("<!doctype html PUBLIC '-//W3C//DTD XHTML 1.0 Tranſitional//EN'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html SYSTEM 'HTTP://WWW.IBM.COM/DATA/DTD/V11/IBMXHTML1-TRANSITIONAL.DTD'>", HtmlDocumentMode.Quirks),
            ("<!doctype html SYSTEM 'http://www.ibm.com/data/dtd/v11/ibmxhtml1-transitional.dtd?x'>", HtmlDocumentMode.NoQuirks),
            ("<!doctype html SYSTEM 'http://www.ibm.com/data/dtd/v11/ibmxhtml1-tranſitional.dtd'>", HtmlDocumentMode.NoQuirks)
        })
        {
            var tree = Parse(doctype + "<p>X");
            await Assert.That(tree.DocumentMode).IsEqualTo(expected);
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        }
    }

    [Test]
    public async Task LegacyDoctypeModes_ChangeWhetherTableClosesTheOpenParagraph()
    {
        const string body = "<p id=p>A<table id=t><tr><td>B</td></tr></table>";
        foreach (var (doctype, expected, parentName, paragraphText) in new[]
        {
            ("<!doctype html PUBLIC '-//W3C//DTD HTML 4.01 Transitional//EN' ''>", HtmlDocumentMode.Quirks, "p", "AB"),
            ("<!doctype html PUBLIC '-//W3C//DTD HTML 4.01 Transitional//EN' 'legacy.dtd'>", HtmlDocumentMode.LimitedQuirks, "body", "A"),
            ("<!doctype html>", HtmlDocumentMode.NoQuirks, "body", "A")
        })
        {
            var raw = doctype + body;
            var tree = Parse(raw);
            var table = ById(tree, "t");
            await Assert.That(tree.DocumentMode).IsEqualTo(expected);
            await Assert.That(tree.Nodes[table.Parent!.Value].Name).IsEqualTo(parentName);
            await Assert.That(tree.TextContent(ById(tree, "p").Id)).IsEqualTo(paragraphText);
            await Assert.That(tree.TextContent(table.Id)).IsEqualTo("B");
            await Assert.That(table.Source!.Value.Start).IsEqualTo(raw.IndexOf("<table", StringComparison.Ordinal));
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await CheckLinksAndSpans(tree, raw.Length);
        }
    }

    [Test]
    public async Task LateAndFragmentDoctypes_DoNotReplaceTheAlreadyEstablishedMode()
    {
        const string legacy = "<!doctype html PUBLIC 'HTML'>";
        foreach (var (raw, expected, doctypes) in new[]
        {
            ("<!doctype html>" + legacy + "<p>X", HtmlDocumentMode.NoQuirks, 1),
            ("<!doctype html><head>" + legacy + "</head><body><p>X", HtmlDocumentMode.NoQuirks, 1),
            ("<!doctype html><body>" + legacy + "<p>X", HtmlDocumentMode.NoQuirks, 1),
            ("<body><!doctype html><p>X", HtmlDocumentMode.Quirks, 0)
        })
        {
            var tree = Parse(raw);
            await Assert.That(tree.DocumentMode).IsEqualTo(expected);
            await Assert.That(tree.Nodes.Count(node => node.Kind == HtmlTreeNodeKind.Doctype)).IsEqualTo(doctypes);
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        }
        var fragment = Parse(legacy + "<p id=p>A<table id=t><tr><td>B</td></tr></table>", new(Fragment: new("body")));
        await Assert.That(fragment.DocumentMode).IsEqualTo(HtmlDocumentMode.NoQuirks);
        await Assert.That(fragment.Nodes.Any(node => node.Kind == HtmlTreeNodeKind.Doctype)).IsFalse();
        await Assert.That(ById(fragment, "t").Parent).IsEqualTo((int?)fragment.Root);
        await Assert.That(fragment.TextContent(ById(fragment, "p").Id)).IsEqualTo("A");
        await Assert.That(fragment.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
    }

    [Test]
    public async Task ForeignFragments_BreakOutToHtmlWithoutLosingTheAdjustedContext()
    {
        foreach (var (contextName, ns, foreignName) in new[]
        {
            ("svg", HtmlNamespaces.Svg, "g"),
            ("math", HtmlNamespaces.MathMl, "mrow")
        })
        {
            var raw = $"<{foreignName} id='before'><p id='html'>H</p><{foreignName} id='after'/>";
            var tree = Parse(raw, new(Fragment: new(contextName, ns)));
            var before = ById(tree, "before");
            var html = ById(tree, "html");
            var after = ById(tree, "after");
            await Assert.That(before.Namespace).IsEqualTo(ns);
            await Assert.That(html.Namespace).IsEqualTo(HtmlNamespaces.Html);
            await Assert.That(after.Namespace).IsEqualTo(ns);
            foreach (var node in new[] { before, html, after })
                await Assert.That(node.Parent).IsEqualTo((int?)tree.Root);
            await Assert.That(tree.TextContent(html.Id)).IsEqualTo("H");
            await Assert.That(tree.Nodes[before.Id].Children.Count).IsEqualTo(0);
            await Assert.That(tree.Diagnostics.Any(d => d.IncompleteCoverage)).IsFalse();
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await CheckLinksAndSpans(tree, raw.Length);
        }
    }

    [Test]
    public async Task ForeignFragmentContexts_ApplyIntegrationPointsAndForeignTokenAdjustments()
    {
        HtmlAttribute[] encoding = [new(new("encoding", default, []), new("TEXT/HTML", default, []))];
        foreach (var (context, raw, htmlId, foreignId, foreignName, ns) in new[]
        {
            (new HtmlFragmentContext("foreignObject", HtmlNamespaces.Svg), "<p id='html'>H</p><svg><lineargradient id='foreign'/></svg>", "html", "foreign", "linearGradient", HtmlNamespaces.Svg),
            (new HtmlFragmentContext("desc", HtmlNamespaces.Svg), "<p id='html'>H</p><svg><lineargradient id='foreign'/></svg>", "html", "foreign", "linearGradient", HtmlNamespaces.Svg),
            (new HtmlFragmentContext("title", HtmlNamespaces.Svg), "<p id='html'>H</p><svg><lineargradient id='foreign'/></svg>", "html", "foreign", "linearGradient", HtmlNamespaces.Svg),
            (new HtmlFragmentContext("mi", HtmlNamespaces.MathMl), "<mglyph id='foreign'/><b id='html'>H</b>", "html", "foreign", "mglyph", HtmlNamespaces.MathMl),
            (new HtmlFragmentContext("annotation-xml", HtmlNamespaces.MathMl, encoding), "<p id='html'>H</p><svg><lineargradient id='foreign'/></svg>", "html", "foreign", "linearGradient", HtmlNamespaces.Svg),
            (new HtmlFragmentContext("svg", HtmlNamespaces.Svg), "<![CDATA[A&<B>]]><lineargradient id='foreign' viewbox='0 0 1 1' xlink:href='#x'/><p id='html'>H</p>", "html", "foreign", "linearGradient", HtmlNamespaces.Svg)
        })
        {
            var tree = Parse(raw, new(Fragment: context));
            await Assert.That(ById(tree, htmlId).Namespace).IsEqualTo(HtmlNamespaces.Html);
            var foreign = ById(tree, foreignId);
            await Assert.That(foreign.Namespace).IsEqualTo(ns);
            await Assert.That(foreign.Name).IsEqualTo(foreignName);
            await Assert.That(tree.Nodes[tree.Root].Attributes.Count).IsEqualTo(0);
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await Assert.That(tree.Diagnostics.Any(d => d.IncompleteCoverage)).IsFalse();
            if (raw.StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                await Assert.That(tree.TextContent(tree.Root)).IsEqualTo("A&<B>H");
                await Assert.That(foreign.Attributes.Any(a => a.Name == "viewBox")).IsTrue();
                await Assert.That(foreign.Attributes.Single(a => a.Name == "href").Namespace).IsEqualTo(HtmlNamespaces.XLink);
            }
            await CheckLinksAndSpans(tree, raw.Length);
        }
        var budgeted = ExternalHtmlReader.Parse("<p>X", new(Fragment: new("svg", HtmlNamespaces.Svg)), new() { MaxNodes = 1 });
        await Assert.That(budgeted.Status).IsEqualTo(HtmlTokenizationStatus.Partial);
        await Assert.That(budgeted.Diagnostics.Any(d => d.Code == "tree-node-budget" && d.IncompleteCoverage)).IsTrue();
    }

    [Test]
    public async Task FragmentOwnerDocumentMode_ControlsTableRecoveryAndSurvivesIgnoredDoctypes()
    {
        foreach (var ownerMode in new[] { HtmlDocumentMode.NoQuirks, HtmlDocumentMode.LimitedQuirks, HtmlDocumentMode.Quirks })
        {
            const string raw = "<!doctype html><p id='p'>Before<table id='t'><tr><td>X</td></tr></table>After";
            var tree = Parse(raw, new(Fragment: new("body", OwnerDocumentMode: ownerMode)));
            var p = ById(tree, "p");
            var table = ById(tree, "t");
            await Assert.That(tree.DocumentMode).IsEqualTo(ownerMode);
            await Assert.That(table.Parent).IsEqualTo((int?)(ownerMode == HtmlDocumentMode.Quirks ? p.Id : tree.Root));
            await Assert.That(tree.TextContent(p.Id)).IsEqualTo(ownerMode == HtmlDocumentMode.Quirks ? "BeforeXAfter" : "Before");
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await Assert.That(tree.Nodes.Any(n => n.Kind == HtmlTreeNodeKind.Doctype)).IsFalse();
            await CheckLinksAndSpans(tree, raw.Length);
        }
        var foreign = Parse("<p id='p'>Before<table id='t'><tr><td>X</td></tr></table>",
            new(Fragment: new("svg", HtmlNamespaces.Svg, OwnerDocumentMode: HtmlDocumentMode.Quirks)));
        await Assert.That(foreign.DocumentMode).IsEqualTo(HtmlDocumentMode.Quirks);
        await Assert.That(ById(foreign, "t").Parent).IsEqualTo((int?)ById(foreign, "p").Id);
        await Assert.That(foreign.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        await Assert.That(() => ExternalHtmlReader.Parse("X", new(Fragment: new("body", OwnerDocumentMode: (HtmlDocumentMode)99))))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task FragmentFormAncestry_SuppliesOnlyThePointerAndPreservesInsertionParents()
    {
        const string raw = "<form id='first'><div id='holder'><input id='before'></form><form id='later'><input id='after'></form></div>";
        foreach (var context in new[]
        {
            new HtmlFragmentContext("body"),
            new HtmlFragmentContext("div", HasExternalFormAncestor: true),
            new HtmlFragmentContext("form"),
            new HtmlFragmentContext("form", HasExternalFormAncestor: true)
        })
        {
            var tree = Parse(raw, new(Fragment: context));
            var inheritedForm = context.HasExternalFormAncestor || context.Name == "form";
            var holder = ById(tree, "holder");
            var later = ById(tree, "later");
            await Assert.That(tree.Elements().Any(n => n.Attributes.Any(a => a.Name == "id" && a.Value.Value == "first"))).IsEqualTo(!inheritedForm);
            await Assert.That(holder.Parent).IsEqualTo((int?)(inheritedForm ? tree.Root : ById(tree, "first").Id));
            await Assert.That(ById(tree, "before").Parent).IsEqualTo((int?)holder.Id);
            await Assert.That(later.Parent).IsEqualTo((int?)holder.Id);
            await Assert.That(ById(tree, "after").Parent).IsEqualTo((int?)later.Id);
            await Assert.That(later.Source!.Value.Start).IsEqualTo(raw.IndexOf("<form id='later'", StringComparison.Ordinal));
            await Assert.That(tree.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await CheckLinksAndSpans(tree, raw.Length);
        }
        const string tableRaw = "<form id='table-form'><tr><td><input id='cell'></td></tr></form>";
        foreach (var hasAncestor in new[] { false, true })
        {
            var table = Parse(tableRaw, new(Fragment: new("table", HasExternalFormAncestor: hasAncestor)));
            await Assert.That(table.Elements().Count(n => n.Name == "form")).IsEqualTo(hasAncestor ? 0 : 1);
            await Assert.That(table.Nodes[ById(table, "cell").Parent!.Value].Name).IsEqualTo("td");
            await Assert.That(table.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
            await CheckLinksAndSpans(table, tableRaw.Length);
        }
        const string templateRaw = "<template id='template'><form id='inside'><input id='control'></form></template><form id='ignored'>X</form><form id='later'>Y</form>";
        var template = Parse(templateRaw, new(Fragment: new("div", HasExternalFormAncestor: true)));
        var content = ById(template, "template").TemplateContent!.Value;
        var inside = template.Elements(content).Single(n => n.Name == "form");
        await Assert.That(inside.Parent).IsEqualTo((int?)content);
        await Assert.That(template.Elements(content).Single(n => n.Name == "input").Parent).IsEqualTo((int?)inside.Id);
        await Assert.That(template.Elements().Count(n => n.Name == "form")).IsEqualTo(1);
        await Assert.That(ById(template, "later").Parent).IsEqualTo((int?)template.Root);
        await Assert.That(template.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        await CheckLinksAndSpans(template, templateRaw.Length);
        const string fragmentRaw = "<form id='f'><input id='i'></form>";
        var fragment = Parse(fragmentRaw, new(Fragment: new("template", HasExternalFormAncestor: true)));
        var fragmentForm = ById(fragment, "f");
        await Assert.That(fragmentForm.Parent).IsEqualTo((int?)fragment.Root);
        await Assert.That(ById(fragment, "i").Parent).IsEqualTo((int?)fragmentForm.Id);
        await Assert.That(fragment.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        await CheckLinksAndSpans(fragment, fragmentRaw.Length);
        const string templateTableRaw = "<table id='table'><form id='table-form'></form><tr><td><input id='cell'></td></tr></table><form id='later'></form>";
        var templateTable = Parse(templateTableRaw, new(Fragment: new("template", HasExternalFormAncestor: true)));
        await Assert.That(ById(templateTable, "table-form").Parent).IsEqualTo((int?)ById(templateTable, "table").Id);
        await Assert.That(templateTable.Nodes[ById(templateTable, "cell").Parent!.Value].Name).IsEqualTo("td");
        await Assert.That(ById(templateTable, "later").Parent).IsEqualTo((int?)templateTable.Root);
        await Assert.That(templateTable.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
        await CheckLinksAndSpans(templateTable, templateTableRaw.Length);
        var empty = ExternalHtmlReader.Parse("", new(Fragment: new("div", HasExternalFormAncestor: true)), new() { MaxNodes = 1 });
        await Assert.That(empty.Nodes.Count).IsEqualTo(1);
        await Assert.That(empty.Status).IsEqualTo(HtmlTokenizationStatus.Complete);
    }
}
