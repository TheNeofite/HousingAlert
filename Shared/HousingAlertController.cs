using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace HousingAlert.Shared;

/// <summary>
/// The services a housing alert host provides. Both Azu's Secret Vault and the standalone
/// Housing Alert plugin build the same runtime from this.
/// </summary>
internal sealed class HousingAlertHost
{
    public required string DisplayName { get; init; }

    /// <summary>Unique ImGui id of the favorite popup, so two hosts can coexist.</summary>
    public required string WindowId { get; init; }

    public required IDalamudPluginInterface PluginInterface { get; init; }

    public required IDataManager DataManager { get; init; }

    public required IChatGui ChatGui { get; init; }

    public required INotificationManager NotificationManager { get; init; }

    public required IPluginLog PluginLog { get; init; }

    public required IFramework Framework { get; init; }

    /// <summary>The JSON object the housing alert settings are stored in.</summary>
    public required JObject Settings { get; init; }

    /// <summary>Persists <see cref="Settings"/>; returns false when saving failed.</summary>
    public required Func<bool> SaveSettings { get; init; }
}

/// <summary>
/// Watches the public PaissaDB housing API (the data behind zhu.codes/paissa) for open plots
/// on a chosen world and notifies in game when a plot matches the server/district/size filter.
/// This runtime is host-agnostic: it owns polling, favorites, notifications and the popup UI,
/// while the host only supplies services and drives the lifecycle callbacks.
/// </summary>
internal sealed class HousingAlertController : IDisposable
{
    private const string ApiBase = "https://paissadb.zhu.codes";
    private const int MaxNotificationsPerCheck = 5;
    private const int MaxPollMinutes = 12 * 60;
    private const float PopupWidth = 430f;
    private const int MatchesPerPage = 30;

    /// <summary>The offered poll intervals for the regular background check.</summary>
    private static readonly (string Label, int Minutes)[] PollOptions =
    [
        ("Every 3 hours", 3 * 60),
        ("Every 6 hours", 6 * 60),
        ("Every 12 hours", 12 * 60),
    ];

    /// <summary>Delay before a changed filter triggers a new request, so edits can settle.</summary>
    private static readonly TimeSpan RecheckDelay = TimeSpan.FromSeconds(3);

    /// <summary>Selectable delays for "Remind me later", at most three days.</summary>
    private static readonly (string Label, TimeSpan Delay)[] ReminderOptions =
    [
        ("10 minutes", TimeSpan.FromMinutes(10)),
        ("30 minutes", TimeSpan.FromMinutes(30)),
        ("1 hour", TimeSpan.FromHours(1)),
        ("3 hours", TimeSpan.FromHours(3)),
        ("6 hours", TimeSpan.FromHours(6)),
        ("12 hours", TimeSpan.FromHours(12)),
        ("1 day", TimeSpan.FromDays(1)),
        ("3 days", TimeSpan.FromDays(3)),
    ];

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly string[] DataCenterOrder =
    [
        "Chaos", "Light", "Aether", "Crystal", "Dynamis", "Primal", "Elemental", "Gaia", "Mana", "Meteor", "Materia",
    ];

    // The client's World sheet can lag behind live data-center assignments (for example it still
    // lists Shiva under Chaos), so the current mapping is kept here, cross-checked with the
    // Lodestone server status page. Unknown worlds fall back to the client sheet.
    private static readonly Dictionary<string, string> DataCenters = new(StringComparer.Ordinal)
    {
        ["Adamantoise"] = "Aether",
        ["Cactuar"] = "Aether",
        ["Faerie"] = "Aether",
        ["Gilgamesh"] = "Aether",
        ["Jenova"] = "Aether",
        ["Midgardsormr"] = "Aether",
        ["Sargatanas"] = "Aether",
        ["Siren"] = "Aether",
        ["Cerberus"] = "Chaos",
        ["Louisoix"] = "Chaos",
        ["Moogle"] = "Chaos",
        ["Omega"] = "Chaos",
        ["Phantom"] = "Chaos",
        ["Ragnarok"] = "Chaos",
        ["Sagittarius"] = "Chaos",
        ["Spriggan"] = "Chaos",
        ["Balmung"] = "Crystal",
        ["Brynhildr"] = "Crystal",
        ["Coeurl"] = "Crystal",
        ["Diabolos"] = "Crystal",
        ["Goblin"] = "Crystal",
        ["Malboro"] = "Crystal",
        ["Mateus"] = "Crystal",
        ["Zalera"] = "Crystal",
        ["Cuchulainn"] = "Dynamis",
        ["Halicarnassus"] = "Dynamis",
        ["Kraken"] = "Dynamis",
        ["Maduin"] = "Dynamis",
        ["Marilith"] = "Dynamis",
        ["Rafflesia"] = "Dynamis",
        ["Seraph"] = "Dynamis",
        ["Aegis"] = "Elemental",
        ["Atomos"] = "Elemental",
        ["Carbuncle"] = "Elemental",
        ["Garuda"] = "Elemental",
        ["Gungnir"] = "Elemental",
        ["Kujata"] = "Elemental",
        ["Tonberry"] = "Elemental",
        ["Typhon"] = "Elemental",
        ["Alexander"] = "Gaia",
        ["Bahamut"] = "Gaia",
        ["Durandal"] = "Gaia",
        ["Fenrir"] = "Gaia",
        ["Ifrit"] = "Gaia",
        ["Ridill"] = "Gaia",
        ["Tiamat"] = "Gaia",
        ["Ultima"] = "Gaia",
        ["Alpha"] = "Light",
        ["Lich"] = "Light",
        ["Odin"] = "Light",
        ["Phoenix"] = "Light",
        ["Raiden"] = "Light",
        ["Shiva"] = "Light",
        ["Twintania"] = "Light",
        ["Zodiark"] = "Light",
        ["Anima"] = "Mana",
        ["Asura"] = "Mana",
        ["Chocobo"] = "Mana",
        ["Hades"] = "Mana",
        ["Ixion"] = "Mana",
        ["Masamune"] = "Mana",
        ["Pandaemonium"] = "Mana",
        ["Titan"] = "Mana",
        ["Bismarck"] = "Materia",
        ["Ravana"] = "Materia",
        ["Sephirot"] = "Materia",
        ["Sophia"] = "Materia",
        ["Zurvan"] = "Materia",
        ["Belias"] = "Meteor",
        ["Mandragora"] = "Meteor",
        ["Ramuh"] = "Meteor",
        ["Shinryu"] = "Meteor",
        ["Unicorn"] = "Meteor",
        ["Valefor"] = "Meteor",
        ["Yojimbo"] = "Meteor",
        ["Zeromus"] = "Meteor",
        ["Behemoth"] = "Primal",
        ["Excalibur"] = "Primal",
        ["Exodus"] = "Primal",
        ["Famfrit"] = "Primal",
        ["Hyperion"] = "Primal",
        ["Lamia"] = "Primal",
        ["Leviathan"] = "Primal",
        ["Ultros"] = "Primal",
    };

    private static readonly string[] FavoriteDistricts =
    [
        "Mist",
        "The Lavender Beds",
        "The Goblet",
        "Shirogane",
        "Empyreum",
    ];

    private readonly HousingAlertHost _host;
    private readonly List<WorldEntry> _worlds = [];
    private readonly HashSet<string> _seenPlots = [];
    private readonly HashSet<string> _dismissedFavorites = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cancellation = new();
    private List<HousingPlot> _favoritePopupPlots = [];
    private DateTime _favoriteSnoozeUntil = DateTime.MinValue;
    private bool _favoritePopupRequested;
    private bool _focusFavoritePopup;
    private int _reminderOptionIndex;
    private int _favoriteDistrictIndex;
    private int _favoritePlot;
    private int _favoriteSize = HousingFavorite.AnySize;
    private int _matchPage;

    private ICallGateSubscriber<string, object>? _lifestream;
    private HousingAlertSettings _settings;
    private IReadOnlyList<HousingPlot> _matches = [];
    private DateTime _lastCheck;
    private DateTime _nextCheck = DateTime.MinValue;
    private string? _lastError;
    private bool _fetching;
    private bool _disposed;

    public HousingAlertController(HousingAlertHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _settings = HousingAlertSettings.Load(host.Settings);
        _favoriteSnoozeUntil = _settings.FavoriteSnoozeUntil;

        // The regular check only exists for the three offered intervals. Older or hand-edited
        // values are moved to the nearest one once instead of poll more often than intended.
        if (!PollOptions.Any(option => option.Minutes == _settings.PollMinutes))
        {
            _settings.PollMinutes = PollOptions
                .MinBy(option => Math.Abs(option.Minutes - _settings.PollMinutes))
                .Minutes;
            SaveSettings();
        }

        var sheet = _host.DataManager.GetExcelSheet<World>();
        if (sheet != null)
        {
            foreach (var world in sheet)
            {
                var worldName = world.Name.ExtractText();
                if (world.RowId == 0 || !world.IsPublic || worldName.Length == 0)
                    continue;

                // Cloud test worlds and other cloud data centers are not real servers.
                if (world.DataCenter.Value.IsCloud)
                    continue;

                var dataCenter = DataCenters.TryGetValue(worldName, out var known)
                    ? known
                    : world.DataCenter.Value.Name.ExtractText();
                _worlds.Add(new WorldEntry((int)world.RowId, worldName, dataCenter));
            }

            _worlds.Sort((left, right) =>
            {
                var byGroup = DataCenterRank(left.DataCenter).CompareTo(DataCenterRank(right.DataCenter));
                if (byGroup != 0)
                    return byGroup;

                byGroup = string.Compare(left.DataCenter, right.DataCenter, StringComparison.Ordinal);
                return byGroup != 0
                    ? byGroup
                    : string.Compare(left.Name, right.Name, StringComparison.Ordinal);
            });
        }

        _lifestream = _host.PluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
    }

    /// <summary>Call on framework updates to run the timed check.</summary>
    public void OnFrameworkUpdate()
    {
        if (_disposed || _fetching || DateTime.Now < _nextCheck)
            return;

        _nextCheck = DateTime.Now.AddMinutes(Math.Clamp(_settings.PollMinutes, 1, MaxPollMinutes));
        _fetching = true;
        var worldId = _settings.WorldId;
        var filter = _settings.ToFilter();
        _ = FetchAsync(worldId, filter);
    }

    /// <summary>Call after a login so the first check runs immediately.</summary>
    public void OnLogin() => _nextCheck = DateTime.MinValue;

    public void DrawSettings()
    {
        ImGui.TextWrapped("Watches the open plots of PaissaDB (the data behind zhu.codes/paissa) and notifies "
            + "you in game when a plot matches your server, district and size filter.");
        ImGui.Spacing();

        DrawWorldSelection();
        DrawSizeFilter();
        DrawDistrictFilter();

        var maxPrice = _settings.MaxPrice;
        ImGui.SetNextItemWidth(160f);
        if (ImGui.InputInt("Maximum price (0 = no limit)", ref maxPrice))
        {
            _settings.MaxPrice = Math.Max(0, maxPrice);
            SaveSettings();
        }

        var pollIndex = Array.FindIndex(PollOptions, option => option.Minutes == _settings.PollMinutes);
        ImGui.SetNextItemWidth(200f);
        if (ImGui.BeginCombo("Check every", PollOptions[Math.Max(0, pollIndex)].Label))
        {
            for (var i = 0; i < PollOptions.Length; i++)
            {
                if (!ImGui.Selectable(PollOptions[i].Label, i == pollIndex))
                    continue;

                _settings.PollMinutes = PollOptions[i].Minutes;
                SaveSettings();
                ScheduleRecheck();
            }

            ImGui.EndCombo();
        }

        var toast = _settings.ToastNotification;
        if (ImGui.Checkbox("Show a Dalamud notification", ref toast))
        {
            _settings.ToastNotification = toast;
            SaveSettings();
        }

        if (ImGui.Button("Check now"))
            _nextCheck = DateTime.MinValue;

        if (_nextCheck != DateTime.MinValue && _nextCheck > DateTime.Now)
        {
            ImGui.SameLine();
            var remaining = _nextCheck - DateTime.Now;
            ImGui.TextDisabled(remaining.TotalSeconds < 120
                ? $"next check in {(int)Math.Ceiling(remaining.TotalSeconds)}s"
                : $"next check in {(int)Math.Ceiling(remaining.TotalMinutes)} min");
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear notification history"))
            _seenPlots.Clear();

        ImGui.Separator();
        DrawStatus();

        ImGui.Separator();
        DrawFavorites();

        ImGui.Separator();
        ImGui.TextUnformatted("Matching plots:");
        if (_matches.Count == 0)
        {
            ImGui.TextDisabled("None yet.");
            return;
        }

        var pageCount = Math.Max(1, (_matches.Count + MatchesPerPage - 1) / MatchesPerPage);
        _matchPage = Math.Clamp(_matchPage, 0, pageCount - 1);
        foreach (var plot in _matches.Skip(_matchPage * MatchesPerPage).Take(MatchesPerPage))
        {
            var favorite = IsFavorite(plot);
            if (ImGui.SmallButton($"{(favorite ? "★" : "☆")}##favorite{plot.Key}"))
                ToggleFavorite(plot);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(favorite ? "Remove from favorites" : "Add to favorites");

            ImGui.SameLine();
            var entries = plot.LottoEntries is { } count ? $", {count} lottery entries" : string.Empty;
            var lottery = plot.LotteryDescription;
            ImGui.BulletText(
                $"{plot.DistrictName} W{plot.Ward + 1} P{plot.Plot + 1} "
                + $"({plot.SizeName}, {plot.Price / 1_000_000f:0.###}m, {plot.BidderTypeName}{entries})"
                + (lottery.Length > 0 ? $" - {lottery}" : string.Empty));
            ImGui.SameLine();
            DrawLifestreamButton(plot);
        }

        if (pageCount > 1)
        {
            ImGui.Spacing();
            ImGui.BeginDisabled(_matchPage == 0);
            if (ImGui.Button("Previous page"))
                _matchPage--;
            ImGui.EndDisabled();

            ImGui.SameLine();
            ImGui.TextUnformatted($"Page {_matchPage + 1} / {pageCount} ({_matches.Count} plots)");

            ImGui.SameLine();
            ImGui.BeginDisabled(_matchPage >= pageCount - 1);
            if (ImGui.Button("Next page"))
                _matchPage++;
            ImGui.EndDisabled();
        }
    }

    private void DrawFavorites()
    {
        ImGui.TextUnformatted("Favorites:");
        ImGui.SetNextItemWidth(180f);
        if (ImGui.BeginCombo("District##favoriteDistrict", FavoriteDistricts[_favoriteDistrictIndex]))
        {
            for (var i = 0; i < FavoriteDistricts.Length; i++)
            {
                if (ImGui.Selectable($"{FavoriteDistricts[i]}##favoriteDistrict{i}", i == _favoriteDistrictIndex))
                    _favoriteDistrictIndex = i;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        if (ImGui.InputInt("Plot (0 = any)##favoritePlot", ref _favoritePlot))
            _favoritePlot = Math.Clamp(_favoritePlot, 0, 60);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        if (ImGui.BeginCombo("Size##favoriteSize", HousingFavorite.SizeLabel(_favoriteSize)))
        {
            for (var size = HousingFavorite.AnySize; size <= 2; size++)
            {
                if (ImGui.Selectable(HousingFavorite.SizeLabel(size), size == _favoriteSize))
                    _favoriteSize = size;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button("Add favorite"))
            AddFavorite(new HousingFavorite(FavoriteDistricts[_favoriteDistrictIndex], _favoritePlot, _favoriteSize));

        if (_settings.Favorites.Count == 0)
        {
            ImGui.TextDisabled("No favorites yet. Matching favorites are marked with a star.");
            return;
        }

        foreach (var favorite in _settings.Favorites.ToList())
        {
            ImGui.BulletText(favorite.DisplayName);
            ImGui.SameLine();
            if (ImGui.SmallButton($"Remove##removeFavorite{favorite.Key}"))
                RemoveFavorite(favorite);
        }
    }

    private bool IsFavorite(HousingPlot plot)
        => _settings.Favorites.Any(favorite => favorite.Matches(plot));

    private void ToggleFavorite(HousingPlot plot)
    {
        var existing = _settings.Favorites.FirstOrDefault(favorite => favorite.Matches(plot));
        if (existing is not null)
        {
            RemoveFavorite(existing);
            return;
        }

        AddFavorite(new HousingFavorite(plot.DistrictName, plot.Plot + 1, plot.Size));
    }

    private void AddFavorite(HousingFavorite favorite)
    {
        if (_settings.Favorites.Any(existing => existing.Key == favorite.Key))
            return;

        _settings.Favorites.Add(favorite);
        SaveSettings();
    }

    private void RemoveFavorite(HousingFavorite favorite)
    {
        if (_settings.Favorites.RemoveAll(existing => existing.Key == favorite.Key) > 0)
            SaveSettings();
    }

    private void DrawWorldSelection()
    {
        var current = _worlds.FirstOrDefault(world => world.Id == _settings.WorldId);
        var label = current.Name is null ? $"World {_settings.WorldId}" : $"{current.Name} ({current.DataCenter})";
        ImGui.SetNextItemWidth(260f);
        if (!ImGui.BeginCombo("Server", label))
            return;

        string? lastDataCenter = null;
        foreach (var world in _worlds)
        {
            if (!string.Equals(world.DataCenter, lastDataCenter, StringComparison.Ordinal))
            {
                lastDataCenter = world.DataCenter;
                var region = DataCenterRegion(world.DataCenter);
                ImGui.TextDisabled(region.Length == 0 ? world.DataCenter : $"{world.DataCenter} ({region})");
            }

            ImGui.Indent();
            if (ImGui.Selectable($"{world.Name}##world{world.Id}", world.Id == _settings.WorldId))
            {
                _settings.WorldId = world.Id;
                _seenPlots.Clear();
                ScheduleRecheck();
                SaveSettings();
            }

            ImGui.Unindent();
        }

        ImGui.EndCombo();
    }

    private static int DataCenterRank(string name)
    {
        var index = Array.IndexOf(DataCenterOrder, name);
        return index < 0 ? int.MaxValue : index;
    }

    private static string DataCenterRegion(string name) => name switch
    {
        "Chaos" or "Light" => "EU",
        "Aether" or "Crystal" or "Dynamis" or "Primal" => "NA",
        "Elemental" or "Gaia" or "Mana" or "Meteor" => "JP",
        "Materia" => "OCE",
        _ => string.Empty,
    };

    private readonly record struct WorldEntry(int Id, string Name, string DataCenter);

    private void DrawSizeFilter()
    {
        ImGui.TextUnformatted("House size:");
        ImGui.SameLine();
        Checkbox("Small", _settings.SizeSmall, value => _settings.SizeSmall = value);
        ImGui.SameLine();
        Checkbox("Medium", _settings.SizeMedium, value => _settings.SizeMedium = value);
        ImGui.SameLine();
        Checkbox("Large", _settings.SizeLarge, value => _settings.SizeLarge = value);
    }

    private void DrawDistrictFilter()
    {
        ImGui.TextUnformatted("District:");
        ImGui.SameLine();
        Checkbox("Mist", _settings.DistrictMist, value => _settings.DistrictMist = value);
        ImGui.SameLine();
        Checkbox("Lavender Beds", _settings.DistrictLavenderBeds, value => _settings.DistrictLavenderBeds = value);
        ImGui.SameLine();
        Checkbox("Goblet", _settings.DistrictGoblet, value => _settings.DistrictGoblet = value);
        ImGui.SameLine();
        Checkbox("Shirogane", _settings.DistrictShirogane, value => _settings.DistrictShirogane = value);
        ImGui.SameLine();
        Checkbox("Empyreum", _settings.DistrictEmpyreum, value => _settings.DistrictEmpyreum = value);
    }

    private void Checkbox(string label, bool value, System.Action<bool> apply)
    {
        if (!ImGui.Checkbox(label, ref value))
            return;

        apply(value);
        SaveSettings();
        _seenPlots.Clear();
        ScheduleRecheck();
    }

    /// <summary>
    /// Schedules the next request a few seconds out: several quick filter changes reset the
    /// timer instead of firing one request per click.
    /// </summary>
    private void ScheduleRecheck()
    {
        // A changed filter produces a different list, so start again on the first page.
        _matchPage = 0;
        _nextCheck = DateTime.Now + RecheckDelay;
    }

    private void DrawStatus()
    {
        if (_lastError is not null)
            ImGui.TextColored(ImGuiColors.DalamudRed, $"Last check failed: {_lastError}");
        else if (_lastCheck == default)
            ImGui.TextDisabled("No check yet.");
        else
            ImGui.TextUnformatted($"Last check: {_lastCheck:HH:mm:ss} - {_matches.Count} matching plot(s).");

        if (_fetching)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("Checking...");
        }
    }

    private async Task FetchAsync(int worldId, HousingAlertFilter filter)
    {
        var token = _cancellation.Token;
        try
        {
            using var response = await Http.GetAsync(new Uri($"{ApiBase}/worlds/{worldId}"), token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var plots = PaissaResponse.ParseAndFilter(json, filter);
            Post(() => OnFetched(plots));
        }
        catch (OperationCanceledException)
        {
            // The controller was unloaded while the request ran.
        }
#pragma warning disable CA1031 // A failed request is reported in the UI instead of escaping the task.
        catch (Exception ex)
        {
            var message = ex.Message;
            try
            {
                _host.PluginLog.Warning(ex, "Housing Alert: the PaissaDB request failed.");
            }
#pragma warning disable CA1031 // Logging must not hide the original failure.
            catch (Exception)
            {
            }
#pragma warning restore CA1031

            Post(() => OnFetchFailed(message));
        }
#pragma warning restore CA1031
    }

    private void Post(System.Action action)
    {
        try
        {
            _host.Framework.RunOnFrameworkThread(action);
        }
        catch (ObjectDisposedException)
        {
            // The controller was unloaded before the answer arrived.
        }
    }

    private void OnFetched(IReadOnlyList<HousingPlot> plots)
    {
        if (_disposed)
            return;

        _fetching = false;
        _lastCheck = DateTime.Now;
        _lastError = null;
        _matches = plots;

        // A dismissed favorite only stays dismissed while the plot is still listed; if it
        // disappears and comes back later, the popup should appear again.
        _dismissedFavorites.IntersectWith(plots.Select(plot => plot.Key));

        var current = plots.Select(plot => plot.Key).ToHashSet();
        var newPlots = plots.Where(plot => !_seenPlots.Contains(plot.Key)).ToList();
        _seenPlots.Clear();
        _seenPlots.UnionWith(current);

        foreach (var plot in newPlots.Take(MaxNotificationsPerCheck))
            Notify(plot);

        if (newPlots.Count > MaxNotificationsPerCheck)
        {
            _host.ChatGui.Print(
                $"[{_host.DisplayName}] {newPlots.Count - MaxNotificationsPerCheck} more housing plots match your filter.");
        }
    }

    /// <summary>
    /// Shows a popup for matching favorited plots, independent of the settings window, so the
    /// alert is not missed while the settings are closed. "Remind me later" postpones it.
    /// </summary>
    public void DrawFavoritePopup()
    {
        if (_disposed)
            return;

        RefreshFavoritePopup();
        if (!_favoritePopupRequested)
            return;

        // A normal floating window instead of a modal: no grey veil and the rest of the
        // game/UI stays usable; only this window takes clicks.
        ImGui.SetNextWindowSize(new Vector2(PopupWidth, 0), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(
            ImGui.GetMainViewport().GetCenter(),
            ImGuiCond.Appearing,
            new Vector2(0.5f, 0.5f));
        if (_focusFavoritePopup)
        {
            ImGui.SetNextWindowFocus();
            _focusFavoritePopup = false;
        }

        var open = true;
        if (!ImGui.Begin(
                $"Favorite housing plot available###{_host.WindowId}",
                ref open,
                ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoCollapse
                | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.End();
            return;
        }

        try
        {
            ImGui.TextWrapped("One of your favorited housing plots is available:");
            ImGui.Spacing();
            foreach (var plot in _favoritePopupPlots.Take(8))
            {
                var lottery = plot.LotteryDescription;
                ImGui.BulletText(
                    $"{plot.DistrictName} W{plot.Ward + 1} P{plot.Plot + 1} "
                    + $"({plot.SizeName}, {plot.Price / 1_000_000f:0.###}m)"
                    + (lottery.Length > 0 ? $" - {lottery}" : string.Empty));
            }

            if (_favoritePopupPlots.Count > 8)
                ImGui.TextDisabled($"... and {_favoritePopupPlots.Count - 8} more.");

            ImGui.Spacing();
            if (ImGui.Button("Alles klar"))
            {
                foreach (var plot in _favoritePopupPlots)
                    _dismissedFavorites.Add(plot.Key);
                CloseFavoritePopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("Remind me later"))
                SnoozeFavoritePopup();

            ImGui.SameLine();
            ImGui.SetNextItemWidth(130f);
            if (ImGui.BeginCombo("##favoriteReminderDelay", ReminderOptions[_reminderOptionIndex].Label))
            {
                for (var i = 0; i < ReminderOptions.Length; i++)
                {
                    if (ImGui.Selectable(ReminderOptions[i].Label, i == _reminderOptionIndex))
                        _reminderOptionIndex = i;
                }

                ImGui.EndCombo();
            }
        }
        finally
        {
            ImGui.End();
        }

        if (!open)
        {
            // Closing with the X behaves like "Remind me later".
            SnoozeFavoritePopup();
        }
    }

    /// <summary>
    /// Postpones the favorite popup for the selected delay and persists it, so a game or
    /// plugin restart does not bring the popup back early.
    /// </summary>
    private void SnoozeFavoritePopup()
    {
        _favoriteSnoozeUntil = DateTime.Now + ReminderOptions[_reminderOptionIndex].Delay;
        _settings.FavoriteSnoozeUntil = _favoriteSnoozeUntil;
        SaveSettings();
        CloseFavoritePopup();
    }

    private void RefreshFavoritePopup()
    {
        if (_favoritePopupRequested
            || DateTime.Now < _favoriteSnoozeUntil
            || _matches.Count == 0)
        {
            return;
        }

        var favorites = _matches
            .Where(IsFavorite)
            .Where(plot => !_dismissedFavorites.Contains(plot.Key))
            .ToList();
        if (favorites.Count == 0)
            return;

        _favoritePopupPlots = favorites;
        _favoritePopupRequested = true;
        _focusFavoritePopup = true;
    }

    private void CloseFavoritePopup()
    {
        _favoritePopupRequested = false;
        _favoritePopupPlots = [];
    }

    private void OnFetchFailed(string message)
    {
        if (_disposed)
            return;

        _fetching = false;
        _lastCheck = DateTime.Now;
        _lastError = message;
    }

    private void Notify(HousingPlot plot)
    {
        var message = $"{plot.DistrictName} W{plot.Ward + 1} P{plot.Plot + 1} "
            + $"({plot.SizeName}, {plot.Price / 1_000_000f:0.###}m, {plot.BidderTypeName})";
        _host.ChatGui.Print($"[{_host.DisplayName}] Housing available: {message}");

        if (!_settings.ToastNotification)
            return;

        _host.NotificationManager.AddNotification(new Notification
        {
            Type = NotificationType.Info,
            Title = "Housing plot available",
            Content = message,
            InitialDuration = TimeSpan.FromSeconds(10),
        });
    }

    private void DrawLifestreamButton(HousingPlot plot)
    {
        if (_lifestream is null)
            return;

        var available = IsLifestreamLoaded();
        ImGui.BeginDisabled(!available);
        if (ImGui.SmallButton($"Lifestream##{plot.Key}"))
            TravelTo(plot);
        ImGui.EndDisabled();

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(available
                ? $"Travel to {plot.LifestreamCommand}"
                : "Lifestream is not loaded.");
        }
    }

    private void TravelTo(HousingPlot plot)
    {
        try
        {
            _lifestream?.InvokeAction(plot.LifestreamCommand);
        }
#pragma warning disable CA1031 // A failing IPC provider must not break the settings window.
        catch (Exception ex)
        {
            _host.PluginLog.Warning(ex, "Housing Alert: Lifestream could not travel to the plot.");
        }
#pragma warning restore CA1031
    }

    private bool IsLifestreamLoaded()
        => _host.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, "Lifestream", StringComparison.Ordinal));

    private void SaveSettings()
    {
        _settings.Save(_host.Settings);
        _host.SaveSettings();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cancellation.Cancel();
        _cancellation.Dispose();
        _lifestream = null;
        _matches = [];
        _seenPlots.Clear();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HousingAlert/1.0");
        return client;
    }
}
