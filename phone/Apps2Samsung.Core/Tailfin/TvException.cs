namespace Tailfin;

/// <summary>What kept a TV from doing what the phone asked; the app has a sentence for each.</summary>
public enum TvProblem
{
    /// <summary>LG: port 9991 is closed: Key Server off, or another device.</summary>
    KeyServerOff,
    /// <summary>LG: the six characters do not open the key.</summary>
    WrongPassphrase,
    /// <summary>LG: port 9922 is closed or refuses the key: Developer Mode is off.</summary>
    DeveloperModeOff,
    /// <summary>Fire TV: port 5555 is closed: ADB debugging is off.</summary>
    AdbOff,
    /// <summary>Fire TV: nobody pressed Allow on the TV.</summary>
    NotAllowed,
    /// <summary>The TV took the package but did not install it; the message has its reason.</summary>
    InstallFailed,
    /// <summary>LG: the Developer Mode session could not be extended.</summary>
    RenewFailed,
}

public sealed class TvException(TvProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    public TvProblem Problem { get; } = problem;
}
