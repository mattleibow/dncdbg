namespace DncDbg.Remote;

public sealed record PrivateBootstrapIdentity(
    string Platform, string Architecture, string RuntimeVersion,
    string RuntimeBuildId, string RuntimeHash, string DbiBuildId, string DbiHash,
    string DacBuildId, string DacHash);

/// <summary>
/// Admission rules for the private in-process DBI bootstrap. The agent calls private DBI exports and a
/// hand-written ICorDebug layout, so only CoreCLR major versions known to have that ABI are admitted.
/// Each launch binds the observed runtime/DBI/DAC build IDs and hashes to the deployed images.
/// </summary>
public static class PrivateBootstrapPolicy
{
    public const int MinimumRuntimeMajor = 11;
    public const string Bootstrap = "coreclr-dbi-v1";
    public static IReadOnlyList<string> RequiredExports { get; } = Array.AsReadOnly(new[] { "DllMain", "CoreCLRCreateCordbObject3" });
    private static readonly (string Platform, string Architecture)[] Targets =
    [
        ("Android", "Arm64"), ("Android", "X64"), ("iOSSimulator", "Arm64"), ("iOSDevice", "Arm64"),
        ("MacOSNativeHost", "Arm64"), ("LinuxNativeHost", "X64"), ("LinuxNativeHost", "Arm64"),
    ];
    public static RemoteCapabilities NativeHostCapabilities(string runtimeDirectory)
    {
        string platform = OperatingSystem.IsMacOS() ? "MacOSNativeHost" :
            OperatingSystem.IsLinux() ? "LinuxNativeHost" : throw new PlatformNotSupportedException("Native hosting is POSIX-only.");
        string extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        string clrPath = Path.Combine(runtimeDirectory, "libcoreclr" + extension);
        long length = new FileInfo(clrPath).Length;
        if (length is < 64 or > 256 * 1024 * 1024)
            throw new InvalidDataException("Invalid CoreCLR image size.");
        byte[] clrImage = File.ReadAllBytes(clrPath);
        NativeImageIdentity clr = NativeImageIdentity.Read(clrImage, platform);
        NativeImageIdentity dbi = NativeImageIdentity.Read(Path.Combine(runtimeDirectory, "libmscordbi" + extension), platform);
        NativeImageIdentity dac = NativeImageIdentity.Read(Path.Combine(runtimeDirectory, "libmscordaccore" + extension), platform);
        var observed = new PrivateBootstrapIdentity(platform, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            ApplicationProfiles.RuntimeVersion(clrImage), clr.BuildId, clr.CodeHash,
            dbi.BuildId, dbi.CodeHash, dac.BuildId, dac.CodeHash);
        if (Validate(observed, RequiredExports) is { } error)
            throw new PlatformNotSupportedException(error);
        return new(observed.RuntimeVersion, platform, true, null, Bootstrap, observed,
            "Native-hosted private CoreCLR; the same target agent and generated model as mobile.",
            RemoteContract.ModelVersion, "coreclr",
            ["sourceBreakpoints", "threads", "modules", "scopes", "variables", "safeEvaluate", "pause", "stepIn", "next", "stepOut", "exceptions"]);
    }

    public static string? Validate(PrivateBootstrapIdentity observed, IReadOnlyCollection<string> exports)
    {
        if (!Targets.Contains((observed.Platform, observed.Architecture)))
            return $"Unsupported private bootstrap platform/architecture {observed.Platform}/{observed.Architecture}. No cross-platform DBI fallback.";
        if (RuntimeMajor(observed.RuntimeVersion) is not >= MinimumRuntimeMajor)
            return $"Private bootstrap requires CoreCLR {MinimumRuntimeMajor} or later; observed runtime version '{observed.RuntimeVersion}'.";
        bool macho = observed.Platform is "iOSSimulator" or "iOSDevice" or "MacOSNativeHost";
        foreach (string id in new[] { observed.RuntimeBuildId, observed.DbiBuildId, observed.DacBuildId })
            if (!Hex(id, macho ? 32 : 8, macho ? 32 : 64))
                return "Private bootstrap images need valid build identities; observed " + observed + ".";
        foreach (string hash in new[] { observed.RuntimeHash, observed.DbiHash, observed.DacHash })
            if (!Hex(hash, 64, 64))
                return "Private bootstrap images need SHA-256 code hashes; observed " + observed + ".";
        if (observed.RuntimeBuildId == observed.DbiBuildId || observed.DbiBuildId == observed.DacBuildId ||
            observed.RuntimeBuildId == observed.DacBuildId)
            return "Runtime, DBI and DAC must be three distinct images.";
        foreach (string required in RequiredExports)
            if (!exports.Contains(required))
                return $"Target DBI is missing required private export '{required}'. Activation refused; never substitute desktop DBI.";
        return null;
    }

    /// <summary>True when both identities describe the same runtime/DBI/DAC images.</summary>
    public static bool SameImages(PrivateBootstrapIdentity expected, PrivateBootstrapIdentity observed) =>
        expected with { RuntimeVersion = "" } == observed with { RuntimeVersion = "" } &&
        RuntimeMajor(expected.RuntimeVersion) == RuntimeMajor(observed.RuntimeVersion);

    public static int? RuntimeMajor(string? version)
    {
        int dot = version?.IndexOf('.') ?? -1;
        return dot > 0 && int.TryParse(version.AsSpan(0, dot), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int major) ? major : null;
    }

    private static bool Hex(string? value, int minimum, int maximum) =>
        value is { Length: var length } && length >= minimum && length <= maximum && length % 2 == 0 &&
        value.All(Uri.IsHexDigit) && value.Any(x => x != '0');
}
