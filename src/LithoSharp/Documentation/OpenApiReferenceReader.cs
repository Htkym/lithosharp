using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LithoSharp.Documentation;

internal sealed partial class OpenApiReferenceReader(JsonElement root, bool includeSchemas)
{
    internal static ApiMember[] Read(byte[] bytes, bool includeSchemas = false)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("openapi", out var version)
            || version.ValueKind != JsonValueKind.String || !version.GetString()!.StartsWith("3.", StringComparison.Ordinal))
            throw new ArgumentException("OpenAPI 3 JSON is required.");
        return new OpenApiReferenceReader(root, includeSchemas).ReadMembers();
    }

    private ApiMember[] ReadMembers()
    {
        Validate(root, "Root");
        var result = new List<ApiMember>();
        var hasPaths = root.TryGetProperty("paths", out var paths);
        var hasHooks = root.TryGetProperty("webhooks", out var hooks) &&
            root.GetProperty("openapi").GetString()!.StartsWith("3.1.", StringComparison.Ordinal);
        if (hasPaths)
            ReadOperations(paths, result, webhook: false);
        if (hasHooks)
            ReadOperations(hooks, result, webhook: true);
        if (includeSchemas && root.TryGetProperty("components", out var components)
            && components.TryGetProperty("schemas", out var schemas))
        {
            if (schemas.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("OpenAPI components.schemas must be an object.");
            foreach (var schema in schemas.EnumerateObject())
            {
                var id = "S:" + schema.Name;
                var html = "<p><code>" + Html.Encode(id) + "</code></p>" + Schema(schema.Value, new(StringComparer.Ordinal));
                var obj = schema.Value.ValueKind == JsonValueKind.Object;
                var fingerprints = Fingerprints(schema.Value, "Schema");
                result.Add(new(id, schema.Name, obj ? Text(schema.Value, "description") : "", html, obj && Flag(schema.Value, "deprecated"))
                {
                    ContractContent = fingerprints.Contract,
                    DocumentationContent = fingerprints.Documentation,
                    ObsoleteContent = fingerprints.Obsolete,
                    ParsedBodyHtml = html
                });
            }
        }
        else if (!hasPaths && !hasHooks)
            throw new ArgumentException("OpenAPI paths must be an object.");
        return result.ToArray();
    }

    private void ReadOperations(JsonElement paths, List<ApiMember> result, bool webhook)
    {
        if (paths.ValueKind != JsonValueKind.Object)
            throw new ArgumentException(webhook ? "OpenAPI webhooks must be an object." : "OpenAPI paths must be an object.");
        foreach (var path in paths.EnumerateObject())
        {
            if (!webhook && path.Name.StartsWith("x-", StringComparison.Ordinal))
                continue;
            var pathItem = Object(path.Value, "path " + path.Name);
            foreach (var operation in pathItem.EnumerateObject().Where(property => property.Name is "get" or "put" or "post" or "delete" or "options" or "head" or "patch" or "trace"))
            {
                var value = Object(operation.Value, "operation");
                var id = "O:" + operation.Name.ToUpperInvariant() + (webhook ? " webhook:" : " ") + path.Name;
                var title = Text(value, "summary", id[2..]);
                var description = Text(value, "description");
                var html = new StringBuilder("<p><code>" + Html.Encode(id[2..]) + "</code></p><p>" + Html.Encode(description) + "</p>");
                var parameters = new Dictionary<(string Name, string Location), JsonElement>();
                foreach (var scope in new[] { pathItem, value })
                {
                    if (!scope.TryGetProperty("parameters", out var scoped))
                        continue;
                    if (scoped.ValueKind != JsonValueKind.Array)
                        throw new ArgumentException("OpenAPI parameters must be an array.");
                    var declared = new HashSet<(string, string)>();
                    foreach (var item in scoped.EnumerateArray())
                    {
                        var parameter = Object(item, "parameter");
                        var key = (Text(parameter, "name"), Text(parameter, "in"));
                        if (key.Item1.Length == 0 || key.Item2 is not ("query" or "header" or "path" or "cookie"))
                            throw new ArgumentException("OpenAPI parameter requires a name and a query, header, path or cookie location.");
                        if (!declared.Add(key))
                            throw new ArgumentException("Duplicate OpenAPI parameter: " + key.Item1 + " in " + key.Item2);
                        if (key.Item2 == "path" && !Flag(parameter, "required"))
                            throw new ArgumentException("OpenAPI path parameter must be required: " + key.Item1);
                        var hasSchema = parameter.TryGetProperty("schema", out _);
                        var hasContent = parameter.TryGetProperty("content", out var parameterContent);
                        if (hasSchema == hasContent)
                            throw new ArgumentException("OpenAPI parameter requires exactly one of schema or content: " + key.Item1);
                        if (hasContent && (parameterContent.ValueKind != JsonValueKind.Object || parameterContent.EnumerateObject().Count() != 1))
                            throw new ArgumentException("OpenAPI parameter content must contain exactly one media type: " + key.Item1);
                        parameters[key] = parameter;
                    }
                }
                if (parameters.Count > 0)
                {
                    html.Append("<section><h2>Parameters</h2><dl>");
                    foreach (var (key, parameter) in parameters)
                    {
                        html.Append("<dt><code>").Append(Html.Encode(key.Name)).Append("</code> (").Append(Html.Encode(key.Location))
                            .Append(Flag(parameter, "required") ? ", required" : ", optional").Append(Flag(parameter, "deprecated") ? ", deprecated" : "").Append(")</dt><dd><p>")
                            .Append(Html.Encode(Text(parameter, "description"))).Append("</p>");
                        html.Append(parameter.TryGetProperty("schema", out var schema) ? SchemaFor(parameter, schema) : Content(parameter));
                        AppendExamples(html, parameter);
                        html.Append("</dd>");
                    }
                    html.Append("</dl></section>");
                }
                if (value.TryGetProperty("requestBody", out var request))
                {
                    var body = Object(request, "request body");
                    html.Append("<section><h2>Request body</h2><p>").Append(Flag(body, "required") ? "Required" : "Optional")
                        .Append("</p><p>").Append(Html.Encode(Text(body, "description"))).Append("</p>").Append(Content(body, required: true)).Append("</section>");
                }
                html.Append("<section><h2>Responses</h2>");
                if (!value.TryGetProperty("responses", out var responses))
                    html.Append("<p>Responses are not specified.</p>");
                else
                {
                    if (responses.ValueKind != JsonValueKind.Object || !responses.EnumerateObject().Any(response => !response.Name.StartsWith("x-", StringComparison.Ordinal)))
                        throw new ArgumentException("OpenAPI operation responses must be a nonempty object: " + id);
                    foreach (var response in responses.EnumerateObject())
                    {
                        if (response.Name.StartsWith("x-", StringComparison.Ordinal))
                            continue;
                        var responseValue = Object(response.Value, "response " + response.Name);
                        html.Append("<div><h3>").Append(Html.Encode(response.Name)).Append("</h3><p>").Append(Html.Encode(Text(responseValue, "description", required: true)))
                            .Append("</p>").Append(Content(responseValue)).Append("</div>");
                    }
                }
                html.Append("</section>");
                var effective = value.EnumerateObject().ToDictionary(field => field.Name, field => field.Value, StringComparer.Ordinal);
                if (parameters.Count > 0)
                    effective["parameters"] = JsonSerializer.SerializeToElement(parameters.OrderBy(parameter => parameter.Key.Location, StringComparer.Ordinal)
                        .ThenBy(parameter => parameter.Key.Name, StringComparer.Ordinal).Select(parameter => parameter.Value).ToArray(), SiteJson.Default.Elements);
                foreach (var name in new[] { "servers", "security" })
                    if (!effective.ContainsKey(name))
                    {
                        if (name == "servers" && pathItem.TryGetProperty(name, out var pathValue))
                            effective[name] = pathValue;
                        else if (root.TryGetProperty(name, out var rootValue))
                            effective[name] = rootValue;
                    }
                var fingerprints = Fingerprints(JsonSerializer.SerializeToElement(effective, SiteJson.Default.ElementMap));
                var bodyHtml = html.ToString();
                result.Add(new(id, title, description, bodyHtml, Flag(value, "deprecated"))
                { ContractContent = fingerprints.Contract, DocumentationContent = fingerprints.Documentation, ObsoleteContent = fingerprints.Obsolete, ParsedBodyHtml = bodyHtml });
            }
        }
    }

    private (string Contract, string Documentation, string Obsolete) Fingerprints(JsonElement operation, string rootKind = "Operation")
    {
        var documentation = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var obsolete = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        void Write(Utf8JsonWriter writer, JsonElement element, string kind, string path, HashSet<string> active)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (kind != "Data" && !kind.EndsWith("Map", StringComparison.Ordinal) && element.TryGetProperty("$ref", out var referenceValue)
                    && (kind != "Schema" || element.EnumerateObject().Count() == 1))
                {
                    var reference = referenceValue.GetString()!;
                    if (active.Add(reference))
                    {
                        Write(writer, kind == "Schema" ? Reference(reference) : Object(element, kind == "Path" ? "path fingerprint" : kind), kind, path, active);
                        active.Remove(reference);
                    }
                    else
                    {
                        writer.WriteStartObject();
                        writer.WriteString("$ref", "recursive:" + reference);
                        writer.WriteEndObject();
                    }
                    return;
                }
                writer.WriteStartObject();
                foreach (var field in element.EnumerateObject().OrderBy(field => field.Name, StringComparer.Ordinal))
                {
                    var fieldPath = path + "/" + field.Name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
                    if (kind != "Data" && !kind.EndsWith("Map", StringComparison.Ordinal)
                        && (field.Name is "description" or "summary" or "title" or "example" or "examples" or "externalDocs" || (kind == "Operation" && field.Name == "tags")))
                    {
                        using var data = new MemoryStream();
                        using (var dataWriter = new Utf8JsonWriter(data))
                            Write(dataWriter, field.Value, ChildKind(kind, field.Name), fieldPath, active);
                        documentation[fieldPath] = Encoding.UTF8.GetString(data.ToArray());
                        continue;
                    }
                    if (kind != "Data" && !kind.EndsWith("Map", StringComparison.Ordinal) && field.Name == "deprecated")
                    {
                        if (Flag(element, "deprecated"))
                            obsolete[fieldPath] = true;
                        continue;
                    }
                    writer.WritePropertyName(field.Name);
                    if (kind != "Data" && !kind.EndsWith("Map", StringComparison.Ordinal) && field.Name == "$ref")
                    {
                        var reference = field.Value.GetString()!;
                        if (active.Add(reference))
                        {
                            Write(writer, Reference(reference), kind, path, active);
                            active.Remove(reference);
                        }
                        else
                            writer.WriteStringValue("recursive:" + reference);
                    }
                    else
                        Write(writer, field.Value, ChildKind(kind, field.Name), fieldPath, active);
                }
                writer.WriteEndObject();
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    Write(writer, item, kind, path + "/" + (index++).ToString(CultureInfo.InvariantCulture), active);
                writer.WriteEndArray();
            }
            else
                element.WriteTo(writer);
        }
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            Write(writer, operation, rootKind, "", []);
        return (Encoding.UTF8.GetString(stream.ToArray()), JsonSerializer.Serialize(documentation, SiteJson.Default.DocMap), JsonSerializer.Serialize(obsolete, SiteJson.Default.FlagMap));
    }
}
