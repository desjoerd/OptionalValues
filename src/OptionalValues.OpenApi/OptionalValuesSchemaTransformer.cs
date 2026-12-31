using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace OptionalValues.OpenApi;

internal class OptionalValuesSchemaTransformer : IOpenApiSchemaTransformer
{
    /// <summary>
    /// Annotation used by ASP.NET Core's OpenAPI schema service (OpenApiConstants.SchemaId) to
    /// mark a schema as componentized so that it is replaced with a reference to the schema
    /// registered under this ID in #/components/schemas.
    /// </summary>
    private const string SchemaIdAnnotation = "x-schema-id";

    /// <summary>
    /// Underlying types whose schema is currently being generated through GetOrCreateSchemaAsync.
    /// Each such call starts a fresh schema pass that re-runs the schema transformers, so a
    /// self-referencing type would otherwise recurse without end.
    /// </summary>
    private readonly HashSet<Type> _underlyingTypesInProgress = [];

    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        TransformObjectSchema(schema, context);
        await TransformPropertySchema(schema, context, cancellationToken);
    }

    private async Task TransformPropertySchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.JsonPropertyInfo == null)
        {
            return;
        }

        if (!OptionalValue.IsOptionalValueType(context.JsonPropertyInfo.PropertyType))
        {
            return;
        }

        // Get the OpenApiOptions of the current document
        IOptionsMonitor<OpenApiOptions> openApiOptionsSnapshot = context.ApplicationServices.GetRequiredService<IOptionsMonitor<OpenApiOptions>>();
        OpenApiOptions openApiOptions = openApiOptionsSnapshot.Get(context.DocumentName);

        Type underlyingType = OptionalValue.GetUnderlyingType(context.JsonPropertyInfo.PropertyType);
        var underlyingSchemaId = openApiOptions.CreateSchemaReferenceId(
            JsonTypeInfo.CreateJsonTypeInfo(underlyingType, context.JsonTypeInfo.Options));
        var isSchemaReference = !string.IsNullOrEmpty(underlyingSchemaId);

        // Compute the nullability of the underlying value
        var customAttributes = context.JsonPropertyInfo.AttributeProvider?.GetCustomAttributes(false) ?? [];
        var isNullable = !customAttributes.OfType<RequiredAttribute>().Any()
                         && GetOptionalValueIsNullable(context.JsonPropertyInfo.AttributeProvider as MemberInfo);

        if (!_underlyingTypesInProgress.Add(underlyingType))
        {
            // The schema for the underlying type is being generated higher up the call chain
            // (the type references itself). Generating it again would recurse without end.
            // Mark the property as a reference to the component that the in-flight schema
            // pass registers so the framework resolves it to a $ref instead.
            if (isSchemaReference)
            {
                schema.Metadata ??= new Dictionary<string, object>();
                schema.Metadata[SchemaIdAnnotation] = underlyingSchemaId!;
                if (isNullable)
                {
                    schema.Metadata["x-is-nullable-property"] = true;
                }
            }

            return;
        }

        OpenApiSchema underlyingSchema;
        try
        {
            underlyingSchema = await context.GetOrCreateSchemaAsync(underlyingType, cancellationToken: cancellationToken);
        }
        finally
        {
            _underlyingTypesInProgress.Remove(underlyingType);
        }

        schema.Type = underlyingSchema.Type;

        schema.Format = underlyingSchema.Format;
        schema.Properties = underlyingSchema.Properties;
        schema.Items = underlyingSchema.Items;
        schema.AnyOf = underlyingSchema.AnyOf;
        schema.AllOf = underlyingSchema.AllOf;
        schema.OneOf = underlyingSchema.OneOf;
        schema.Not = underlyingSchema.Not;
        schema.AdditionalProperties = underlyingSchema.AdditionalProperties;
        schema.Enum = underlyingSchema.Enum;
        schema.AdditionalPropertiesAllowed = underlyingSchema.AdditionalPropertiesAllowed;
        schema.Required = underlyingSchema.Required;
        schema.Pattern = underlyingSchema.Pattern;

        // Merge annotations
        schema.Description ??= underlyingSchema.Description;
        schema.Default ??= underlyingSchema.Default;
        schema.Example ??= underlyingSchema.Example;

        // Merge the metadata
        if (underlyingSchema.Metadata is not null)
        {
            schema.Metadata ??= new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> keyValuePair in underlyingSchema.Metadata)
            {
                schema.Metadata.TryAdd(keyValuePair.Key, keyValuePair.Value);
            }
        }

        // Patch nullability
        if (isNullable)
        {
            if (!isSchemaReference)
            {
                schema.Type |= JsonSchemaType.Null;
            }
            else
            {
                schema.Metadata ??= new Dictionary<string, object>();
                schema.Metadata["x-is-nullable-property"] = true;
            }
        }
    }

    private void TransformObjectSchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context)
    {
        foreach (JsonPropertyInfo prop in context.JsonTypeInfo.Properties)
        {
            if (OptionalValue.IsOptionalValueType(prop.PropertyType))
            {
                var propAttributes = prop.AttributeProvider?.GetCustomAttributes(false) ?? [];

                // If the property has a [Specified] attribute, mark it as required
                if (propAttributes.Any(x => x.GetType()?.FullName == "OptionalValues.DataAnnotations.SpecifiedAttribute"))
                {
                    schema.Required ??= new HashSet<string>(StringComparer.Ordinal);
                    schema.Required.Add(prop.Name);
                }
                else if (prop.AssociatedParameter is { HasDefaultValue: false, IsMemberInitializer: false }
                    && !context.JsonTypeInfo.Options.RespectRequiredConstructorParameters
                    && !prop.IsRequired
                    && !propAttributes.Any(x => x is JsonRequiredAttribute or RequiredAttribute or RequiredMemberAttribute))
                {
                    // The schema exporter marks non-defaulted constructor parameters as required
                    // even when the serializer accepts an omitted argument.
                    schema.Required?.Remove(prop.Name);
                }
            }
        }
    }

    private static bool GetOptionalValueIsNullable(ICustomAttributeProvider? memberInfo)
    {
        NullabilityInfo? nullabilityInfo = GetOptionalValueNullabilityInfo(memberInfo);
        if (nullabilityInfo == null)
        {
            return false;
        }

        return nullabilityInfo.ReadState == NullabilityState.Nullable;
    }

    private static NullabilityInfo? GetNullabilityInfo(ICustomAttributeProvider memberInfo)
    {
        var nullabilityInfoContext = new NullabilityInfoContext();
        return memberInfo switch
        {
            PropertyInfo propertyInfo => nullabilityInfoContext.Create(propertyInfo),
            FieldInfo fieldInfo => nullabilityInfoContext.Create(fieldInfo),
            ParameterInfo parameterInfo => nullabilityInfoContext.Create(parameterInfo),
            _ => null,
        };
    }

    private static NullabilityInfo? GetOptionalValueNullabilityInfo(ICustomAttributeProvider? memberInfo)
    {
        if (memberInfo == null)
        {
            return null;
        }

        NullabilityInfo? nullabilityInfo = GetNullabilityInfo(memberInfo);
        if (nullabilityInfo == null
            || !OptionalValue.IsOptionalValueType(nullabilityInfo.Type))
        {
            return null;
        }

        return nullabilityInfo.GenericTypeArguments[0];
    }
}