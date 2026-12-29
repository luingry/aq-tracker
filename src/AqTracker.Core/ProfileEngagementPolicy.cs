namespace AqTracker.Core;

public enum AgentProvider { Codex, Claude }

public readonly record struct ProfileActivity(bool IsForeground, bool IsMinimized, bool HasActiveWork, bool HasUnreadWork)
{
    /// <summary>The provider is being used right now, as opposed to only having finished work to read.</summary>
    public bool IsInUse => IsForeground && !IsMinimized || HasActiveWork;
    public bool IsEngaged => IsInUse || HasUnreadWork;
}

public sealed record ProfileGauge(AgentProvider Provider, string Window, QuotaWindow? Quota);

/// <summary>Presentation policy independent of WPF, process discovery and authentication.</summary>
public static class ProfileEngagementPolicy
{
    public static IReadOnlyList<ProfileGauge> Select(ProfileActivity codex, ProfileActivity claude,
        AgentProvider lastProfile, string display, IEnumerable<QuotaWindow> codexWindows, IEnumerable<QuotaWindow> claudeWindows)
    {
        // Unread work alone does not justify an empty "--" Codex gauge (signed out, app-server unavailable):
        // it would stay on screen, with nothing to show, until the completion is read.
        var codexHasQuota = codexWindows.Any(window => window.HasUsage);
        var codexEngaged = codex.IsInUse || codex.HasUnreadWork && codexHasQuota;
        if (codexEngaged && claude.IsEngaged)
            return ForProvider(AgentProvider.Codex, display, codexWindows)
                .Concat(ForProvider(AgentProvider.Claude, display, claudeWindows)).ToArray();
        var fallback = lastProfile == AgentProvider.Codex && !codexHasQuota && claudeWindows.Any(window => window.HasUsage) ? AgentProvider.Claude : lastProfile;
        var provider = claude.IsEngaged ? AgentProvider.Claude : codexEngaged ? AgentProvider.Codex : fallback;
        var windows = provider == AgentProvider.Claude ? claudeWindows : codexWindows;
        return ForProvider(provider, display, windows);
    }

    private static IReadOnlyList<ProfileGauge> ForProvider(AgentProvider provider, string display, IEnumerable<QuotaWindow> windows)
    {
        var result = new List<ProfileGauge>();
        var five = Find(provider, windows, "5h");
        if (display != "7d" && five is not null) result.Add(new(provider, "5h", five));
        if (display != "5h") result.Add(new(provider, "7d", Find(provider, windows, "7d")));
        // An unconnected profile must still have a visible unknown indicator.
        if (result.Count == 0 && provider == AgentProvider.Claude) result.Add(new(provider, display == "5h" ? "5h" : "7d", null));
        return result;
    }

    public static QuotaWindow? Find(AgentProvider provider, IEnumerable<QuotaWindow> windows, string window) => provider == AgentProvider.Codex
        ? window == "5h" ? OfficialCodexQuotaWindows.FiveHours(windows) : OfficialCodexQuotaWindows.Weekly(windows)
        : windows.FirstOrDefault(item => item.Id == (window == "5h" ? "claude:five_hour" : "claude:seven_day"));
}
