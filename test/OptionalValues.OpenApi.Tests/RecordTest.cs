using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.OpenApi;

using OptionalValues.DataAnnotations;

using Shouldly;

namespace OptionalValues.OpenApi.Tests;

public class RecordTest
{
    private sealed record UpdateRequest(
        Guid Id,
        [property: JsonPropertyName("details")] OptionalValue<string?> Note,
        [property: Specified] OptionalValue<int> Quantity,
        [property: JsonRequired] OptionalValue<int> Count,
        [property: Required] OptionalValue<decimal> Price,
        bool Enabled = default);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredPropertiesRespectConstructorSettings(bool respectRequiredConstructorParameters)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.AddOptionalValueSupport();
            options.SerializerOptions.RespectRequiredConstructorParameters = respectRequiredConstructorParameters;
        });
        builder.Services.AddOpenApi(options => options.AddOptionalValueSupport());

        await using WebApplication app = builder.Build();
        app.MapPost("/updates", (UpdateRequest request) => TypedResults.Ok());
        await app.StartAsync();

        IOpenApiDocumentProvider provider = app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        OpenApiDocument document = await provider.GetOpenApiDocumentAsync();
        IOpenApiSchema schema = document.Components!.Schemas![nameof(UpdateRequest)];

        ISet<string> required = schema.Required.ShouldNotBeNull();
        required.ShouldContain("id");
        required.ShouldContain("quantity");
        required.ShouldContain("count");
        required.ShouldContain("price");
        required.ShouldNotContain("enabled");
        required.Contains("details").ShouldBe(respectRequiredConstructorParameters);
        schema.Properties!["details"].Type.ShouldBe(JsonSchemaType.String | JsonSchemaType.Null);
    }
}