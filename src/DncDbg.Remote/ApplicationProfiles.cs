using System.IO.Compression;
using System.Text.Json;

namespace DncDbg.Remote;

public sealed class ApplicationInstallation
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public bool Owned { get; set; }
}

public static class ApplicationProfiles
{
    public static readonly string[] Features = ["sourceBreakpoints", "threads", "modules", "scopes", "variables",
        "safeEvaluate", "pause", "stepIn", "next", "stepOut", "exceptions"];

    /// <summary>
    /// Builds the trusted deployment profile. The expected runtime, DBI and DAC identities are read from
    /// the images inside the package itself, so the launched process must load exactly those images.
    /// </summary>
    public static TargetProfile ForRid(string rid, string agentManifest, string appPath)
    {
        string platform = rid.StartsWith("android-", StringComparison.Ordinal) ? "Android" :
            rid == "iossimulator-arm64" ? "iOSSimulator" : rid == "ios-arm64" ? "iOSDevice" :
            throw new PlatformNotSupportedException("The application RID has no qualified runtime profile.");
        string architecture = rid.EndsWith("-x64", StringComparison.Ordinal) ? "X64" : "Arm64";
        PrivateBootstrapIdentity identity = PackagedRuntime(rid, platform, architecture, appPath);
        TargetAgentIdentity agent = JsonSerializer.Deserialize(File.ReadAllText(agentManifest),
            TargetJson.Default.TargetAgentIdentity) ?? throw new InvalidDataException("Application agent integrity manifest is missing.");
        var profile = new TargetProfile(1, platform == "Android" ? "android" : "ios",
            architecture.ToLowerInvariant(), identity, agent, Features);
        TargetManifestPolicy.ValidateProfile(profile);
        return profile;
    }

    public static PrivateBootstrapIdentity PackagedRuntime(string rid, string platform, string architecture, string appPath)
    {
        string extension = platform == "Android" ? ".so" : ".dylib";
        string[] names = ["libcoreclr" + extension, "libmscordbi" + extension, "libmscordaccore" + extension];
        byte[][] images = new byte[3][];
        if (platform == "Android")
        {
            string agentPath = ApplicationPackagePolicy.AndroidImagePath(rid);
            string abi = agentPath[..agentPath.LastIndexOf('/')];
            using ZipArchive package = ZipFile.OpenRead(appPath);
            if (package.Entries.Count > 20000) throw new InvalidDataException("APK exceeds its entry bound.");
            for (int i = 0; i < names.Length; i++)
            {
                ZipArchiveEntry[] entries = package.Entries.Where(x => x.FullName == abi + "/" + names[i]).ToArray();
                if (entries.Length != 1 || entries[0].Length is <= 0 or > 256 * 1024 * 1024)
                    throw new InvalidDataException($"APK must contain exactly one bounded {abi}/{names[i]}.");
                using Stream stream = entries[0].Open();
                using var copy = new MemoryStream(checked((int)entries[0].Length));
                stream.CopyTo(copy);
                images[i] = copy.ToArray();
            }
        }
        else
        {
            _ = ApplicationPackagePolicy.BundleHash(appPath);
            for (int i = 0; i < names.Length; i++)
            {
                string[] matches = Directory.EnumerateFiles(appPath, names[i], SearchOption.AllDirectories).Take(2).ToArray();
                if (matches.Length != 1 || (File.GetAttributes(matches[0]) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(matches[0]).Length > 256 * 1024 * 1024)
                    throw new InvalidDataException($"App bundle must contain exactly one regular {names[i]}.");
                images[i] = File.ReadAllBytes(matches[0]);
            }
        }
        NativeImageIdentity clr = NativeImageIdentity.Read(images[0], platform);
        NativeImageIdentity dbi = NativeImageIdentity.Read(images[1], platform);
        NativeImageIdentity dac = NativeImageIdentity.Read(images[2], platform);
        return new(platform, architecture, RuntimeVersion(images[0]),
            clr.BuildId, clr.CodeHash, dbi.BuildId, dbi.CodeHash, dac.BuildId, dac.CodeHash);
    }

    /// <summary>Reads the runtime file version from the "@(#)Version" stamp that every CoreCLR build embeds.</summary>
    public static string RuntimeVersion(byte[] image)
    {
        ReadOnlySpan<byte> marker = "@(#)Version "u8;
        int start = image.AsSpan().IndexOf(marker);
        if (start < 0) throw new InvalidDataException("The packaged CoreCLR image has no version stamp.");
        start += marker.Length;
        int end = start;
        while (end < image.Length && end - start < 32 && (char.IsAsciiDigit((char)image[end]) || image[end] == '.')) end++;
        string version = System.Text.Encoding.ASCII.GetString(image, start, end - start);
        return PrivateBootstrapPolicy.RuntimeMajor(version) != null ? version
            : throw new InvalidDataException("The packaged CoreCLR version stamp is malformed.");
    }

    public static async Task<string> CommandAsync(string executable, IEnumerable<string> arguments, CancellationToken token,
        bool allowFailure = false, IReadOnlyDictionary<string, string>? environment = null, string? input = null)
    {
        var command = new CommandSpec { Executable = executable, Arguments = arguments.ToArray(), Input = input,
            Environment = environment?.ToDictionary(x => x.Key, x => x.Value) ?? [] };
        CommandResult result = await RemoteCommand.RunAsync(command, token);
        if (result.ExitCode != 0 && !allowFailure)
            throw new IOException($"{executable} exited {result.ExitCode}: {result.StandardError.Trim()}");
        return result.ExitCode == 0 ? result.StandardOutput.Trim() : "";
    }
}
