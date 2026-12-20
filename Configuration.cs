using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Runtime.Serialization;

namespace HousingAlert;

/// <summary>Persisted plugin configuration.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>
    /// Housing alert settings in the same JSON shape as the Vault module, so the shared
    /// <c>HousingAlertSettings</c> handles both hosts unchanged.
    /// </summary>
    [JsonProperty]
    public JObject Settings { get; private set; } = new();

    [OnDeserialized]
    private void OnDeserialized(StreamingContext _) => Settings ??= new JObject();
}
