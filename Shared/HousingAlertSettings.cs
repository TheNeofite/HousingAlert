using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HousingAlert.Shared;

/// <summary>
/// A district/plot/size combination the user marked as interesting. Plot 0 matches every plot
/// and Size -1 matches every house size, so "all medium houses in the Goblet" is one favorite.
/// </summary>
internal sealed record HousingFavorite(string DistrictName, int Plot, int Size = -1)
{
    public const int AnySize = -1;

    public string Key => $"{DistrictName}:{Plot}:{Size}";

    public bool Matches(HousingPlot plot)
        => string.Equals(DistrictName, plot.DistrictName, StringComparison.Ordinal)
        && (Plot == 0 || Plot == plot.Plot + 1)
        && (Size == AnySize || Size == plot.Size);

    public string DisplayName
    {
        get
        {
            var size = Size == AnySize ? "Any size" : SizeLabel(Size);
            var plot = Plot == 0 ? "any plot" : $"plot {Plot}";
            return $"{DistrictName} - {size}, {plot}";
        }
    }

    public static string SizeLabel(int size) => size switch
    {
        0 => "Small",
        1 => "Medium",
        2 => "Large",
        _ => "Any size",
    };
}

/// <summary>The persisted settings of the Housing Alert module.</summary>
internal sealed class HousingAlertSettings
{
    public int WorldId { get; set; } = 67;
    public bool SizeSmall { get; set; } = true;
    public bool SizeMedium { get; set; } = true;
    public bool SizeLarge { get; set; } = true;
    public bool DistrictMist { get; set; } = true;
    public bool DistrictLavenderBeds { get; set; } = true;
    public bool DistrictGoblet { get; set; } = true;
    public bool DistrictShirogane { get; set; } = true;
    public bool DistrictEmpyreum { get; set; } = true;
    public int MaxPrice { get; set; }
    public int PollMinutes { get; set; } = 180;
    public bool ToastNotification { get; set; } = true;
    public List<HousingFavorite> Favorites { get; set; } = [];

    /// <summary>When "Remind me later" was chosen for the favorite popup; survives a restart.</summary>
    public DateTime FavoriteSnoozeUntil { get; set; } = DateTime.MinValue;

    public static HousingAlertSettings Load(JObject json)
    {
        var defaults = new HousingAlertSettings();
        return new HousingAlertSettings
        {
            WorldId = ReadInt(json, nameof(WorldId), defaults.WorldId),
            SizeSmall = ReadBool(json, nameof(SizeSmall), defaults.SizeSmall),
            SizeMedium = ReadBool(json, nameof(SizeMedium), defaults.SizeMedium),
            SizeLarge = ReadBool(json, nameof(SizeLarge), defaults.SizeLarge),
            DistrictMist = ReadBool(json, nameof(DistrictMist), defaults.DistrictMist),
            DistrictLavenderBeds = ReadBool(json, nameof(DistrictLavenderBeds), defaults.DistrictLavenderBeds),
            DistrictGoblet = ReadBool(json, nameof(DistrictGoblet), defaults.DistrictGoblet),
            DistrictShirogane = ReadBool(json, nameof(DistrictShirogane), defaults.DistrictShirogane),
            DistrictEmpyreum = ReadBool(json, nameof(DistrictEmpyreum), defaults.DistrictEmpyreum),
            MaxPrice = ReadInt(json, nameof(MaxPrice), defaults.MaxPrice),
            PollMinutes = ReadInt(json, nameof(PollMinutes), defaults.PollMinutes),
            ToastNotification = ReadBool(json, nameof(ToastNotification), defaults.ToastNotification),
            Favorites = ReadFavorites(json),
            FavoriteSnoozeUntil = ReadDateTime(json, nameof(FavoriteSnoozeUntil)),
        };
    }

    public void Save(JObject json)
    {
        json[nameof(WorldId)] = WorldId;
        json[nameof(SizeSmall)] = SizeSmall;
        json[nameof(SizeMedium)] = SizeMedium;
        json[nameof(SizeLarge)] = SizeLarge;
        json[nameof(DistrictMist)] = DistrictMist;
        json[nameof(DistrictLavenderBeds)] = DistrictLavenderBeds;
        json[nameof(DistrictGoblet)] = DistrictGoblet;
        json[nameof(DistrictShirogane)] = DistrictShirogane;
        json[nameof(DistrictEmpyreum)] = DistrictEmpyreum;
        json[nameof(MaxPrice)] = MaxPrice;
        json[nameof(PollMinutes)] = PollMinutes;
        json[nameof(ToastNotification)] = ToastNotification;
        if (FavoriteSnoozeUntil > DateTime.MinValue)
            json[nameof(FavoriteSnoozeUntil)] = FavoriteSnoozeUntil.ToString("o");
        else
            json.Remove(nameof(FavoriteSnoozeUntil));
        json[nameof(Favorites)] = new JArray(Favorites.Select(favorite => new JObject
        {
            ["District"] = favorite.DistrictName,
            ["Plot"] = favorite.Plot,
            ["Size"] = favorite.Size,
        }));
    }

    public HousingAlertFilter ToFilter() => new(
        SizeSmall,
        SizeMedium,
        SizeLarge,
        DistrictMist,
        DistrictLavenderBeds,
        DistrictGoblet,
        DistrictShirogane,
        DistrictEmpyreum,
        MaxPrice);

    private static bool ReadBool(JObject json, string key, bool fallback)
        => json[key]?.Type == JTokenType.Boolean ? json.Value<bool>(key) : fallback;

    private static int ReadInt(JObject json, string key, int fallback)
        => json[key]?.Type == JTokenType.Integer ? json.Value<int>(key) : fallback;

    private static DateTime ReadDateTime(JObject json, string key)
    {
        var token = json[key];
        switch (token?.Type)
        {
            // Newtonsoft turns ISO date strings into Date tokens while reading the config.
            case JTokenType.Date:
                var date = token.Value<DateTime>();
                return date.Kind == DateTimeKind.Utc ? date.ToLocalTime() : date;
            case JTokenType.String:
                return DateTime.TryParse(
                    token.Value<string>(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var value)
                        ? value
                        : DateTime.MinValue;
            default:
                return DateTime.MinValue;
        }
    }

    private static List<HousingFavorite> ReadFavorites(JObject json)
    {
        var favorites = new List<HousingFavorite>();
        if (json[nameof(Favorites)] is not JArray entries)
            return favorites;

        foreach (var entry in entries.OfType<JObject>())
        {
            var district = entry.Value<string>("District");
            var plot = entry.Value<int?>("Plot") ?? 0;
            // Older favorites only stored a district and a plot.
            var size = Math.Clamp(entry.Value<int?>("Size") ?? HousingFavorite.AnySize, -1, 2);
            if (string.IsNullOrWhiteSpace(district))
                continue;

            var favorite = new HousingFavorite(district, plot, size);
            if (favorites.Any(existing => existing.Key == favorite.Key))
                continue;

            favorites.Add(favorite);
        }

        return favorites;
    }
}
