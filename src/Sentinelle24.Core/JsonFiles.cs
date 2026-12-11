using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sentinelle24.Core;

/// <summary>
/// Options JSON communes des fichiers d'état : NaN et infini sont acceptés (« NaN » sert de
/// marqueur « pas encore appris »). Sans cela, une seule valeur NaN faisait échouer la sauvegarde.
/// </summary>
public static class JsonFiles
{
    public static JsonSerializerOptions Indented { get; } = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static JsonSerializerOptions Compact { get; } = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
}
