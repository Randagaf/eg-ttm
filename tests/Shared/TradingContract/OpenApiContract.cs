using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using YamlDotNet.RepresentationModel;

namespace EgTtm.TradingContract;

/// <summary>
/// Checks HTTP requests and responses against the shared trade contract
/// <c>Infos/HandelsplatformAPI.yaml</c> (OpenAPI 3.1, draft 0.3.1): path and method, query and header
/// parameters, request body, status code per operation, documented response headers, response body
/// (JSON Schema 2020-12 incl. <c>additionalProperties</c>, patterns, <c>if/then</c>, formats) and the
/// contract's own rules that a schema cannot express (<c>x-maxDecimals</c>, <c>requestId</c> equal to
/// the <c>X-Request-Id</c> header). Every method returns the list of violations; empty means conform.
/// Other OpenAPI 3.1 contracts load with <see cref="Load"/>, e.g. the AIT forecast contract
/// (<c>Infos/openapi-v1.0.yaml</c>: responses as <c>$ref</c>, bodies as <c>application/problem+json</c>).
/// </summary>
public sealed partial class OpenApiContract
{
    private static readonly Uri BaseUri = new("https://eg-ttm.test/trade-contract.json");
    private static readonly Lazy<OpenApiContract> Shared = new(() => Load(FindSpecFile()));

    private readonly JsonObject _spec;
    private readonly EvaluationOptions _options;
    private readonly List<PathTemplate> _paths;

    private OpenApiContract(JsonObject spec)
    {
        _spec = spec;
        MaxDecimalsKeyword.EnsureRegistered();
        _options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true,
            ProcessCustomKeywords = true,
        };
        _options.SchemaRegistry.Register(new JsonNodeBaseDocument(spec, BaseUri));
        _paths = spec["paths"]!.AsObject().Select(p => new PathTemplate(p.Key)).ToList();
    }

    /// <summary>The contract file of this repository, loaded once.</summary>
    public static OpenApiContract Default => Shared.Value;

    /// <summary>Version from <c>info.version</c>, e.g. 0.3.1; also expected in the <c>Api-Version</c> header.</summary>
    public string Version => _spec["info"]!["version"]!.GetValue<string>();

    /// <summary>A copy of the whole contract as JSON (e.g. to walk its examples).</summary>
    public JsonNode Document => _spec.DeepClone();

    public static OpenApiContract Load(string path) => new(YamlToJson.Read(path));

    /// <summary>A file of this repository by its path from the root, e.g. <c>Infos/openapi-v1.0.yaml</c>.</summary>
    public static string RepositoryFile(string relativePath) =>
        Path.Combine(RepositoryRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Checks a request a client sends. <paramref name="pathAndQuery"/> is relative to the server URL.</summary>
    public IReadOnlyList<string> CheckRequest(
        string method,
        string pathAndQuery,
        IReadOnlyDictionary<string, string> headers,
        string? body)
    {
        var errors = new List<string>();
        var (path, query) = SplitQuery(pathAndQuery);
        if (FindOperation(method, path, errors) is not { } match)
        {
            return errors;
        }

        var where = $"{method.ToUpperInvariant()} {match.Template.Text}";
        var parameters = Parameters(match.Template.Text, match.Operation, match.Pointer).ToList();

        foreach (var (name, value) in match.PathValues)
        {
            if (parameters.FirstOrDefault(p => p.In == "path" && p.Name == name) is { } parameter)
            {
                errors.AddRange(Validate(parameter.SchemaPointer, JsonValue.Create(value), $"{where} path parameter {name}"));
            }
        }

        foreach (var (name, value) in query)
        {
            if (parameters.FirstOrDefault(p => p.In == "query" && p.Name == name) is not { } parameter)
            {
                errors.Add($"{where}: query parameter '{name}' is not in the contract");
                continue;
            }

            errors.AddRange(Validate(parameter.SchemaPointer, JsonValue.Create(value), $"{where} query parameter {name}"));
        }

        foreach (var parameter in parameters.Where(p => p.In == "header"))
        {
            if (TryGetHeader(headers, parameter.Name, out var value))
            {
                errors.AddRange(Validate(parameter.SchemaPointer, JsonValue.Create(value), $"{where} header {parameter.Name}"));
            }
            else if (parameter.Required)
            {
                errors.Add($"{where}: required header '{parameter.Name}' is missing");
            }
        }

        if (RequiresAuthentication(match.Operation)
            && !TryGetHeader(headers, "X-API-Key", out _)
            && !(TryGetHeader(headers, "Authorization", out var authorization) && authorization.StartsWith("Bearer ", StringComparison.Ordinal)))
        {
            errors.Add($"{where}: neither X-API-Key nor a Bearer token is sent");
        }

        var requestBody = match.Operation["requestBody"];
        if (requestBody is null)
        {
            if (!string.IsNullOrEmpty(body))
            {
                errors.Add($"{where}: the operation has no request body");
            }
        }
        else if (string.IsNullOrEmpty(body))
        {
            if (requestBody["required"]?.GetValue<bool>() == true)
            {
                errors.Add($"{where}: the request body is required");
            }
        }
        else
        {
            errors.AddRange(ValidateJson(
                $"{match.Pointer}/requestBody/content/application~1json/schema",
                body,
                $"{where} request body"));
        }

        return errors;
    }

    /// <summary>Checks a response a server sends to <paramref name="method"/> <paramref name="pathAndQuery"/>.</summary>
    public IReadOnlyList<string> CheckResponse(
        string method,
        string pathAndQuery,
        int status,
        IReadOnlyDictionary<string, string> headers,
        string? body)
    {
        var errors = new List<string>();
        var (path, _) = SplitQuery(pathAndQuery);
        if (FindOperation(method, path, errors) is not { } match)
        {
            return errors;
        }

        var where = $"{method.ToUpperInvariant()} {match.Template.Text} → {status}";
        var statusKey = status.ToString(CultureInfo.InvariantCulture);
        if (match.Operation["responses"]?[statusKey] is not JsonObject documented)
        {
            errors.Add($"{where}: status {status} is not documented for this operation");
            return errors;
        }

        // A response is inline or a $ref to components/responses.
        var responsePointer = documented["$ref"]?.GetValue<string>().TrimStart('#') ?? $"{match.Pointer}/responses/{statusKey}";
        var response = Navigate(responsePointer);

        if (response["headers"] is JsonObject documentedHeaders)
        {
            foreach (var (name, definition) in documentedHeaders)
            {
                if (!TryGetHeader(headers, name, out var value))
                {
                    errors.Add($"{where}: header '{name}' is missing");
                }
                else if (name == "Retry-After")
                {
                    // Integer seconds, sent as header text.
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 1)
                    {
                        errors.Add($"{where}: Retry-After must be whole seconds ≥ 1, was '{value}'");
                    }
                }
                else if (name == "Api-Version" && value != Version)
                {
                    errors.Add($"{where}: Api-Version is '{value}', the contract is {Version}");
                }
                else if (definition!["$ref"]?.GetValue<string>() is { } headerRef)
                {
                    errors.AddRange(Validate($"{headerRef.TrimStart('#')}/schema", JsonValue.Create(value), $"{where} header {name}"));
                }
            }
        }

        var mediaType = new[] { "application/json", "application/problem+json" }.FirstOrDefault(m => response["content"]?[m] is not null);
        if (mediaType is null)
        {
            if (!string.IsNullOrEmpty(body))
            {
                errors.Add($"{where}: the response has no body in the contract");
            }

            return errors;
        }

        if (string.IsNullOrEmpty(body))
        {
            errors.Add($"{where}: the JSON body is missing");
            return errors;
        }

        var statusPointer = $"{responsePointer}/content/{Escape(mediaType)}/schema";
        errors.AddRange(ValidateJson(statusPointer, body, $"{where} body"));

        // The error body repeats the response header X-Request-Id (contract "Request-ID und Protokollierung").
        if (status >= 400
            && JsonNode.Parse(body) is JsonObject error
            && error["requestId"] is JsonValue requestId
            && TryGetHeader(headers, "X-Request-Id", out var header)
            && requestId.GetValue<string>() != header)
        {
            errors.Add($"{where}: requestId '{requestId}' differs from the X-Request-Id header '{header}'");
        }

        return errors;
    }

    /// <summary>Validates a JSON text against a named component schema, e.g. <c>Position</c>.</summary>
    public IReadOnlyList<string> CheckSchema(string componentSchema, string json) =>
        [.. ValidateJson($"/components/schemas/{componentSchema}", json, componentSchema)];

    /// <summary>The path template of the operation a request goes to, e.g. <c>/positions/{id}</c>; null if unknown.</summary>
    public string? PathTemplateOf(string method, string pathAndQuery)
    {
        var (path, _) = SplitQuery(pathAndQuery);
        return FindOperation(method, path, []) is { } match ? match.Template.Text : null;
    }

    /// <summary>Documented status codes of an operation, e.g. for "every documented status is tested".</summary>
    public IReadOnlyList<int> DocumentedStatuses(string method, string pathTemplate) =>
        _spec["paths"]![pathTemplate]![method.ToLowerInvariant()]!["responses"]!.AsObject()
            .Select(r => int.Parse(r.Key, CultureInfo.InvariantCulture))
            .ToList();

    /// <summary>All operations as (method, path template, operationId).</summary>
    public IEnumerable<(string Method, string Path, string OperationId)> Operations() =>
        from path in _spec["paths"]!.AsObject()
        from operation in path.Value!.AsObject()
        where operation.Key is "get" or "post" or "put" or "delete" or "patch"
        select (operation.Key.ToUpperInvariant(), path.Key, operation.Value!["operationId"]!.GetValue<string>());

    private OperationMatch? FindOperation(string method, string path, List<string> errors)
    {
        foreach (var template in _paths)
        {
            if (template.Match(path) is not { } values)
            {
                continue;
            }

            var operation = _spec["paths"]![template.Text]![method.ToLowerInvariant()];
            if (operation is not JsonObject operationObject)
            {
                errors.Add($"{method} {template.Text}: method not in the contract");
                return null;
            }

            return new OperationMatch(template, values, operationObject, $"/paths/{Escape(template.Text)}/{method.ToLowerInvariant()}");
        }

        errors.Add($"{method} {path}: path not in the contract");
        return null;
    }

    private IEnumerable<Parameter> Parameters(string pathTemplate, JsonObject operation, string operationPointer)
    {
        var pathPointer = $"/paths/{Escape(pathTemplate)}";
        var pathLevel = (_spec["paths"]![pathTemplate]!["parameters"]?.AsArray() ?? []).Select((p, i) => (p!, $"{pathPointer}/parameters/{i}"));
        var operationLevel = (operation["parameters"]?.AsArray() ?? []).Select((p, i) => (p!, $"{operationPointer}/parameters/{i}"));
        foreach (var (node, inlinePointer) in pathLevel.Concat(operationLevel))
        {
            // Either a $ref to components/parameters or an inline parameter at its own position.
            var pointer = node["$ref"]?.GetValue<string>().TrimStart('#') ?? inlinePointer;
            var parameter = Navigate(pointer);
            yield return new Parameter(
                parameter["name"]!.GetValue<string>(),
                parameter["in"]!.GetValue<string>(),
                parameter["required"]?.GetValue<bool>() == true,
                $"{pointer}/schema");
        }
    }

    private JsonObject Navigate(string pointer)
    {
        JsonNode node = _spec;
        foreach (var segment in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var key = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node is JsonArray array ? array[int.Parse(key, CultureInfo.InvariantCulture)]! : node[key]!;
        }

        return (JsonObject)node;
    }

    private bool RequiresAuthentication(JsonObject operation) =>
        operation["security"] is not JsonArray { Count: 0 };

    private IEnumerable<string> ValidateJson(string pointer, string json, string where)
    {
        JsonNode? instance;
        try
        {
            instance = JsonNode.Parse(json);
        }
        catch (JsonException exception)
        {
            return [$"{where}: not valid JSON ({exception.Message})"];
        }

        return Validate(pointer, instance, where);
    }

    private IEnumerable<string> Validate(string pointer, JsonNode? instance, string where)
    {
        var schema = JsonSchema.FromText($$"""{"$ref":"{{BaseUri}}#{{pointer}}"}""");
        var result = schema.Evaluate(instance, _options);
        if (result.IsValid)
        {
            return [];
        }

        // "if" subschemas fail by design when their condition does not apply; they are no violations.
        return result.Details
            .Where(d => d.Errors is { Count: > 0 } && !d.EvaluationPath.ToString().Contains("/if", StringComparison.Ordinal))
            .SelectMany(d => d.Errors!.Select(e => $"{where}: {d.InstanceLocation} {(e.Key.Length == 0 ? "false schema (additionalProperties)" : e.Key)}: {e.Value}"))
            .DefaultIfEmpty($"{where}: does not match the schema")
            .Distinct();
    }

    private static (string Path, List<(string Name, string Value)> Query) SplitQuery(string pathAndQuery)
    {
        var index = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        if (index < 0)
        {
            return (pathAndQuery, []);
        }

        var query = pathAndQuery[(index + 1)..]
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Select(parts => (Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : string.Empty)))
            .ToList();
        return (pathAndQuery[..index], query);
    }

    private static bool TryGetHeader(IReadOnlyDictionary<string, string> headers, string name, out string value)
    {
        foreach (var (key, headerValue) in headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = headerValue;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static string Escape(string segment) =>
        segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static string FindSpecFile() => RepositoryFile("Infos/HandelsplatformAPI.yaml");

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EG-TTM.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new FileNotFoundException("Repository root with EG-TTM.slnx not found above " + AppContext.BaseDirectory);
    }

    private sealed record Parameter(string Name, string In, bool Required, string SchemaPointer);

    private sealed record OperationMatch(PathTemplate Template, Dictionary<string, string> PathValues, JsonObject Operation, string Pointer);

    private sealed partial class PathTemplate
    {
        private readonly Regex _regex;
        private readonly List<string> _names = [];

        public PathTemplate(string text)
        {
            Text = text;
            var pattern = ParameterRegex().Replace(Regex.Escape(text).Replace(@"\{", "{", StringComparison.Ordinal), match =>
            {
                _names.Add(match.Groups[1].Value);
                return "([^/]+)";
            });
            _regex = new Regex($"^{pattern}$", RegexOptions.CultureInvariant);
        }

        public string Text { get; }

        public Dictionary<string, string>? Match(string path)
        {
            var match = _regex.Match(path);
            if (!match.Success)
            {
                return null;
            }

            return _names.Select((name, i) => (name, Uri.UnescapeDataString(match.Groups[i + 1].Value)))
                .ToDictionary(p => p.name, p => p.Item2);
        }

        [GeneratedRegex(@"\{([^}]+)\}")]
        private static partial Regex ParameterRegex();
    }

    /// <summary>YAML (as written by the course tooling) to System.Text.Json nodes with typed scalars.</summary>
    private static class YamlToJson
    {
        public static JsonObject Read(string path)
        {
            using var reader = File.OpenText(path);
            var stream = new YamlStream();
            stream.Load(reader);
            return (JsonObject)Convert(stream.Documents[0].RootNode)!;
        }

        private static JsonNode? Convert(YamlNode node) => node switch
        {
            YamlMappingNode mapping => new JsonObject(mapping.Children.Select(c =>
                KeyValuePair.Create(((YamlScalarNode)c.Key).Value!, Convert(c.Value)))),
            YamlSequenceNode sequence => new JsonArray(sequence.Children.Select(Convert).ToArray()),
            YamlScalarNode scalar => Scalar(scalar),
            _ => throw new NotSupportedException(node.NodeType.ToString()),
        };

        private static JsonNode? Scalar(YamlScalarNode scalar)
        {
            var value = scalar.Value ?? string.Empty;
            if (scalar.Style is YamlDotNet.Core.ScalarStyle.SingleQuoted or YamlDotNet.Core.ScalarStyle.DoubleQuoted
                or YamlDotNet.Core.ScalarStyle.Literal or YamlDotNet.Core.ScalarStyle.Folded)
            {
                return JsonValue.Create(value);
            }

            return value switch
            {
                "null" or "~" or "" => null,
                "true" => JsonValue.Create(true),
                "false" => JsonValue.Create(false),
                _ when IntegerRegex().IsMatch(value) => JsonValue.Create(long.Parse(value, CultureInfo.InvariantCulture)),
                _ when DecimalRegex().IsMatch(value) => JsonValue.Create(decimal.Parse(value, CultureInfo.InvariantCulture)),
                _ => JsonValue.Create(value),
            };
        }
    }

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)$")]
    private static partial Regex IntegerRegex();

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)\.[0-9]+([eE][-+]?[0-9]+)?$")]
    private static partial Regex DecimalRegex();
}
