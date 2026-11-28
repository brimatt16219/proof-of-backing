namespace Pob.Cli;

/// <summary>Exit codes from spec section 10.</summary>
internal static class ExitCodes
{
    public const int Pass = 0;
    public const int Warn = 1;
    public const int Fail = 2;
    public const int Invalid = 3;
    public const int Usage = 64;
    public const int Internal = 70;
}
