using System.Text.Json.Serialization.Metadata;

using DocDrop.Api.Openapi.Contracts;

namespace DocDrop.Api.Http;

public static class ContractJson
{
    /// <summary>
    /// Writes an optional contract member only when it has a value, as OpenAPI's <c>required</c> list implies.
    /// MinimalOpenAPI 1.2 serializes unset optional members as <c>null</c>; required members, nullable or not,
    /// are always written. Applied as a resolver modifier, so the generated JSON metadata keeps working.
    /// </summary>
    public static IServiceCollection OmitUnsetOptionalContractMembers(this IServiceCollection services) =>
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolver = options.SerializerOptions.TypeInfoResolver!.WithAddedModifier(OmitNullOptionalMembers));

    internal static void OmitNullOptionalMembers(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || typeInfo.Type.Namespace != typeof(DocumentResponse).Namespace)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (!property.IsRequired)
            {
                property.ShouldSerialize = static (_, value) => value is not null;
            }
        }
    }
}
