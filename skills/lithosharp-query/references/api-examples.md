# Resolve API references

Use IDs from the connected site's `symbols`. The examples below illustrate the argument shapes.

| Question | Tool | Arguments |
| --- | --- | --- |
| Which overload accepts a string? | `get_api_symbol` | `{"symbol":"M:Demo.Widget.Create(System.String)"}` |
| What does the type represent? | `get_api_symbol` | `{"symbol":"T:Demo.Widget"}` |
| Which query parameters are documented? | `get_api_symbol` | `{"symbol":"O:GET /v1/items"}` |
| How is the response object defined? | `get_api_symbol` | `{"symbol":"S:Item"}` |
| Where does the guide explain the layout? | `search_docs` | `{"query":"レイアウト作成","limit":3}` |

A short type name can match multiple namespaces. Search for the full name, inspect the returned IDs and select the declaration whose namespace and parameter types match the question. Keep the HTTP method and path together for an OpenAPI operation. A missing parameter description means the site provides no description.

An index in a generated directory reflects the last successful build. If the question concerns a newer edit, make that limitation explicit. Read a linked guide with `get_section` before attributing an example to it.
