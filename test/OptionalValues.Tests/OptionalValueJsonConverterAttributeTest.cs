using System.Text.Json;
using System.Text.Json.Serialization;

namespace OptionalValues.Tests;

public class OptionalValueJsonConverterAttributeTest
{
    public class UpperCaseStringJsonConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Assert.NotEqual(JsonTokenType.Null, reader.TokenType);
            return reader.GetString()?.ToUpperInvariant();
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToUpperInvariant());
        }
    }

    private sealed class NullAwareStringConverter : JsonConverter<string>
    {
        public override bool HandleNull => true;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetString() ?? "read null";

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value ?? "wrote null");
    }

    private sealed class NullableNumberConverter : JsonConverter<int?>
    {
        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetInt32();

        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
            => writer.WriteNumberValue(value ?? -1);
    }

    public class ExampleModel
    {
        /// <summary>
        /// JsonStringEnumConverter which is a JsonConverterFactory
        /// </summary>
        [OptionalValueJsonConverter(typeof(JsonStringEnumConverter<ExampleEnum>))]
        public OptionalValue<ExampleEnum> EnumValue { get; set; }

        /// <summary>
        /// Normal converter
        /// </summary>
        [OptionalValueJsonConverter(typeof(UpperCaseStringJsonConverter))]
        public OptionalValue<string?> UpperStringValue { get; set; }
    }

    public enum ExampleEnum
    {
        Foo,
        Bar
    }

    private static readonly JsonSerializerOptions JsonSerializerOptions = new JsonSerializerOptions()
        .AddOptionalValueSupport();

    [Fact]
    public void ShouldSerializeWithCustomConverterOnProperty()
    {
        var model = new ExampleModel
        {
            EnumValue = new OptionalValue<ExampleEnum>(ExampleEnum.Foo),
            UpperStringValue = new OptionalValue<string?>("value"),
        };

        var json = JsonSerializer.Serialize(model, JsonSerializerOptions);
        Assert.Equal("""{"EnumValue":"Foo","UpperStringValue":"VALUE"}""", json);
    }

    [Fact]
    public void ShouldWriteSpecifiedNullWithoutCallingTheConverter()
    {
        var model = new ExampleModel { UpperStringValue = null };

        var json = JsonSerializer.Serialize(model, JsonSerializerOptions);

        Assert.Equal("""{"UpperStringValue":null}""", json);
    }

    [Fact]
    public void ShouldReadSpecifiedNullWithoutCallingTheConverter()
    {
        var json = """{"UpperStringValue":null}""";

        ExampleModel model = JsonSerializer.Deserialize<ExampleModel>(json, JsonSerializerOptions)!;

        Assert.True(model.UpperStringValue.IsSpecified);
        Assert.Null(model.UpperStringValue.SpecifiedValue);
    }

    [Fact]
    public void ShouldRejectNullForNonNullableEnum()
    {
        var json = """{"EnumValue":null}""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ExampleModel>(json, JsonSerializerOptions));
    }

    [Fact]
    public void ShouldPreserveSpecifiedNullForNullableValueTypes()
    {
        var options = new JsonSerializerOptions { Converters = { new NullableNumberConverter() } }
            .AddOptionalValueSupport();

        var values = JsonSerializer.Deserialize<OptionalValue<int?>[]>("[null,42]", options)!;

        Assert.True(values[0].IsSpecified);
        Assert.Null(values[0].SpecifiedValue);
        Assert.Equal("[null,42]", JsonSerializer.Serialize(values, options));
    }

    [Fact]
    public void ShouldPassNullToConvertersThatHandleIt()
    {
        var options = new JsonSerializerOptions { Converters = { new NullAwareStringConverter() } };

        var value = JsonSerializer.Deserialize<OptionalValue<string?>>("null", options);
        var json = JsonSerializer.Serialize(new OptionalValue<string?>(null), options);

        Assert.Equal("read null", value.SpecifiedValue);
        Assert.Equal("\"wrote null\"", json);
    }

    [Fact]
    public void ShouldDeserializeWithCustomConverterOnProperty()
    {
        var json = """{"EnumValue":"Bar","UpperStringValue":"value"}""";
        ExampleModel model = JsonSerializer.Deserialize<ExampleModel>(json, JsonSerializerOptions)!;

        Assert.Equal(ExampleEnum.Bar, model.EnumValue.Value);
        Assert.Equal("VALUE", model.UpperStringValue.Value);
    }
}
