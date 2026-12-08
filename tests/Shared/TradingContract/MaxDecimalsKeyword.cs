using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Json.More;
using Json.Schema;

namespace EgTtm.TradingContract;

/// <summary>
/// The contract's own keyword <c>x-maxDecimals</c>: at most n decimal places for a number (kWh 3,
/// EUR/kWh 5, EUR 2). The contract says schema validators check decimals unreliably, so the server
/// checks them itself; this keyword lets our tests do the same. <c>120</c> and <c>120.0</c> are equal.
/// </summary>
[SchemaKeyword(Name)]
[JsonConverter(typeof(MaxDecimalsKeywordJsonConverter))]
public sealed class MaxDecimalsKeyword(int value) : IJsonSchemaKeyword
{
    public const string Name = "x-maxDecimals";

    private static int _registered;

    public int Value { get; } = value;

    public static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 0)
        {
            SchemaKeywordRegistry.Register<MaxDecimalsKeyword>(TradeContractJsonContext.Default);
        }
    }

    /// <summary>Decimal places of a JSON number without trailing zeros.</summary>
    public static int DecimalPlaces(decimal number) => (number / 1.0000000000000000000000000000m).Scale;

    public KeywordConstraint GetConstraint(
        SchemaConstraint schemaConstraint,
        ReadOnlySpan<KeywordConstraint> localConstraints,
        EvaluationContext context) =>
        new(Name, Evaluate);

    private void Evaluate(KeywordEvaluation evaluation, EvaluationContext context)
    {
        if (evaluation.LocalInstance is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return;
        }

        if (!value.TryGetValue<decimal>(out var number))
        {
            evaluation.Results.Fail(Name, "number cannot be represented as a decimal");
            return;
        }

        var places = DecimalPlaces(number);
        if (places > Value)
        {
            evaluation.Results.Fail(Name, $"{number} has {places} decimal places, at most {Value} allowed");
        }
    }
}

public sealed class MaxDecimalsKeywordJsonConverter : WeaklyTypedJsonConverter<MaxDecimalsKeyword>
{
    public override MaxDecimalsKeyword Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetInt32());

    public override void Write(Utf8JsonWriter writer, MaxDecimalsKeyword value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value.Value);
}

/// <summary>Serializer metadata JsonSchema.Net needs to read the custom keyword.</summary>
[JsonSerializable(typeof(MaxDecimalsKeyword))]
internal sealed partial class TradeContractJsonContext : JsonSerializerContext;
