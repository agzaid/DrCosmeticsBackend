namespace LumaBeauty.Domain.Competitors;

/// <summary>
/// The one standing instruction for automatic price checks: whether the server reads every linked page by itself, and at
/// what time of the shop's day. It also remembers how the latest run went, so an administrator can see that it ran.
/// Nothing here changes a price: a run only reads pages, as the "check all" button does.
/// </summary>
public sealed class ScraperSchedule
{
    /// <summary>The table always holds exactly this row; the database check constraint enforces it.</summary>
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public bool Enabled { get; set; }

    /// <summary>When the run starts, in minutes after midnight on the shop's clock (0 to 1439).</summary>
    public int TimeOfDayMinutes { get; set; }

    /// <summary>
    /// When an administrator last saved the schedule. A run is due only for a moment that came after this: switching the
    /// schedule on at 03:10 does not start the run of 03:00.
    /// </summary>
    public DateTime UpdatedAtUtc { get; set; }

    public string? UpdatedBy { get; set; }

    /// <summary>
    /// When the latest run started. It is also the claim on a scheduled moment: a moment whose run started at or after it
    /// is taken, so two hosts (or a restart) never run the same moment twice.
    /// </summary>
    public DateTime? LastRunStartedAtUtc { get; set; }

    /// <summary>When the latest run ended; null while it is going.</summary>
    public DateTime? LastRunFinishedAtUtc { get; set; }

    /// <summary>How many linked pages the latest run set out to read.</summary>
    public int LastRunTotal { get; set; }

    /// <summary>How many of them it has read so far, with or without finding a price.</summary>
    public int LastRunDone { get; set; }

    /// <summary>How many of those pages showed a price.</summary>
    public int LastRunFound { get; set; }

    /// <summary>The latest run ended before it had read every page (the host stopped, or something failed).</summary>
    public bool LastRunInterrupted { get; set; }
}
