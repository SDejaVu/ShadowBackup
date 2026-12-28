using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShadowBackup.Core.Infrastructure;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Config = Create(indented: true);
    public static readonly JsonSerializerOptions Catalog = Create(indented: true);
    public static readonly JsonSerializerOptions Manifest = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = indented,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
