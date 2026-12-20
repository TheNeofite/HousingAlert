using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HousingAlert.Shared;

/// <summary>One open housing plot returned by PaissaDB.</summary>
internal sealed record HousingPlot(
    int WorldId,
    string WorldName,
    int DistrictId,
    string DistrictName,
    int Ward,
    int Plot,
    int Size,
    int Price,
    int PurchaseSystem,
    int? LottoEntries,
    int LottoPhase,
    DateTimeOffset? LottoPhaseUntil)
{
    public string Key => $"{DistrictId}:{Ward}:{Plot}";

    /// <summary>The remaining time until the next lottery phase, or null when unknown.</summary>
    public string? LotteryCountdown => LottoPhaseUntil is { } until ? FormatRemaining(until) : null;

    /// <summary>
    /// The known lottery stage name. Phase 1 is the game's "Accepting Entries", phase 2 is the
    /// results period where the house can be claimed or the bid refunded, and phase 3 means the
    /// plot is not (yet) available. Other values stay as their raw number.
    /// </summary>
    public string LotteryPhaseName => LottoPhase switch
    {
        1 => "Accepting entries",
        2 => "Results: claim or refund",
        3 => "Not accepting entries",
        _ => $"Phase {LottoPhase}",
    };

    /// <summary>
    /// Whether the plot is sold through the lottery. PaissaDB reports first-come,
    /// first-served plots with an even purchase system and no lottery data.
    /// </summary>
    public bool IsLottery => (PurchaseSystem & 1) != 0;

    /// <summary>
    /// Short text for the lottery state, e.g. "lottery: Accepting entries, ends in 2d 4h".
    /// Plots without lottery data still say whether a lottery applies at all.
    /// </summary>
    public string LotteryDescription
    {
        get
        {
            if (LottoPhase <= 0)
            {
                return IsLottery
                    ? "lottery: phase unknown"
                    : "no lottery (first come, first served)";
            }

            var countdown = LotteryCountdown;
            if (countdown is null)
                return $"lottery: {LotteryPhaseName}";

            // Phase 3 ends when the plot becomes available and accepting entries starts again.
            var countdownLabel = LottoPhase == 3 ? "available in" : "ends in";
            return $"lottery: {LotteryPhaseName}, {countdownLabel} {countdown}";
        }
    }

    private static string? FormatRemaining(DateTimeOffset until)
    {
        var remaining = until - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
            return null;

        if (remaining.TotalDays >= 1)
            return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1)
            return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";
        return $"{Math.Max(1, remaining.Minutes)}m";
    }

    public string SizeName => SizeNameOf(Size);

    /// <summary>
    /// Which bidders the plot accepts, decoded from the lower bits of PaissaDB's
    /// <c>purchase_system</c>: bit 1 is the lottery, bit 2 free companies, bit 3 individuals.
    /// </summary>
    public string BidderTypeName => (PurchaseSystem & 6) switch
    {
        6 => "Both",
        2 => "FC",
        4 => "Individual",
        _ => "Unknown",
    };

    /// <summary>The Lifestream <c>/li</c> address of this plot (ward and plot are 1-based there).</summary>
    public string LifestreamCommand => $"{WorldName}, {DistrictName}, w{Ward + 1} p{Plot + 1}";

    public static string SizeNameOf(int size) => size switch
    {
        0 => "Small",
        1 => "Medium",
        2 => "Large",
        _ => "Unknown",
    };
}

/// <summary>The local server/district/size filter applied to the PaissaDB response.</summary>
internal sealed record HousingAlertFilter(
    bool Small,
    bool Medium,
    bool Large,
    bool Mist,
    bool LavenderBeds,
    bool Goblet,
    bool Shirogane,
    bool Empyreum,
    int MaxPrice)
{
    public bool IncludesSize(int size) => size switch
    {
        0 => Small,
        1 => Medium,
        2 => Large,
        _ => false,
    };

    public bool IncludesDistrict(string name) => name switch
    {
        "Mist" => Mist,
        "The Lavender Beds" => LavenderBeds,
        "The Goblet" => Goblet,
        "Shirogane" => Shirogane,
        "Empyreum" => Empyreum,
        _ => true,
    };
}

/// <summary>Parses and filters the public PaissaDB world response.</summary>
internal static class PaissaResponse
{
    public static IReadOnlyList<HousingPlot> ParseAndFilter(string json, HousingAlertFilter filter)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(filter);

        var world = JsonConvert.DeserializeObject<PaissaWorldDto>(json);
        if (world?.Districts is null)
            return [];

        var plots = new List<HousingPlot>();
        foreach (var district in world.Districts)
        {
            if (!filter.IncludesDistrict(district.Name ?? string.Empty))
                continue;

            foreach (var plot in district.OpenPlots ?? [])
            {
                if (!filter.IncludesSize(plot.Size ?? 0))
                    continue;

                if (filter.MaxPrice > 0 && plot.Price > filter.MaxPrice)
                    continue;

                plots.Add(new HousingPlot(
                    world.Id ?? 0,
                    world.Name ?? string.Empty,
                    district.Id ?? 0,
                    district.Name ?? string.Empty,
                    plot.WardNumber ?? 0,
                    plot.PlotNumber ?? 0,
                    plot.Size ?? 0,
                    plot.Price ?? 0,
                    plot.PurchaseSystem ?? 0,
                    plot.LottoEntries,
                    plot.LottoPhase ?? 0,
                    plot.LottoPhaseUntil is { } until && until > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(until)
                        : null));
            }
        }

        return plots
            .OrderBy(x => x.DistrictName, StringComparer.Ordinal)
            .ThenBy(x => x.Ward)
            .ThenBy(x => x.Plot)
            .ToList();
    }

    // Every numeric field is nullable: PaissaDB sends null for unknown values, and a
    // non-nullable int would make the whole deserialization fail with
    // "Error converting value {null}".
    private sealed class PaissaWorldDto
    {
        [JsonProperty("id")] public int? Id { get; set; }
        [JsonProperty("name")] public string? Name { get; set; }
        [JsonProperty("districts")] public List<PaissaDistrictDto>? Districts { get; set; }
    }

    private sealed class PaissaDistrictDto
    {
        [JsonProperty("id")] public int? Id { get; set; }
        [JsonProperty("name")] public string? Name { get; set; }
        [JsonProperty("open_plots")] public List<PaissaPlotDto>? OpenPlots { get; set; }
    }

    private sealed class PaissaPlotDto
    {
        [JsonProperty("ward_number")] public int? WardNumber { get; set; }
        [JsonProperty("plot_number")] public int? PlotNumber { get; set; }
        [JsonProperty("size")] public int? Size { get; set; }
        [JsonProperty("price")] public int? Price { get; set; }
        [JsonProperty("purchase_system")] public int? PurchaseSystem { get; set; }
        [JsonProperty("lotto_entries")] public int? LottoEntries { get; set; }
        [JsonProperty("lotto_phase")] public int? LottoPhase { get; set; }
        [JsonProperty("lotto_phase_until")] public long? LottoPhaseUntil { get; set; }
    }
}
