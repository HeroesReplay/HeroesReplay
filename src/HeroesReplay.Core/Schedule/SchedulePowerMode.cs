namespace HeroesReplay.Core.Schedule;

/// <summary>What the machine does after a stream night's drain.</summary>
public enum SchedulePowerMode
{
    /// <summary>Leave Windows running. Spectate holds until the next stream window.</summary>
    None,

    /// <summary>Sleep (S3) after the drain. A wake timer resumes the session.</summary>
    Sleep,

    /// <summary>Hibernate after the drain. A wake timer resumes the session.</summary>
    Hibernate,
}
