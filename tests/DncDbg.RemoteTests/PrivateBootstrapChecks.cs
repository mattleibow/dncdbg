using DncDbg.Remote;
using System.Buffers.Binary;
using System.IO.Compression;

internal static class PrivateBootstrapChecks
{
    public static void Run(Action<bool, string> check)
    {
        string[] exports = [.. PrivateBootstrapPolicy.RequiredExports];
        var net11 = new PrivateBootstrapIdentity("Android", "Arm64", "11.0.0-rc.1.26425.128",
            "F741D77EAE68D01DA37161129423DEC3AA9DFBF9", "E2FAE5E1F10FA61CDE54D9CC8E6E4537C3EDCE24B8E0216E078F655B04EACC92",
            "25A4607527A49B76F797C582AFB6D45338D2DB85", "363A647DCADB9D8200F2098B9C4313A6EC38735D970B6F2890D7A9951932A52A",
            "5A52173745A3C9B69D48A6A27B9E045C5DEAC1B4", "7956F691D19540801FC55E91D7F2F7258E26C0107C3F7E2B8AF709850E0AA3DB");
        check(PrivateBootstrapPolicy.Validate(net11, exports) == null, "CoreCLR 11 private bootstrap identity accepted");
        check(PrivateBootstrapPolicy.Validate(net11 with { RuntimeVersion = "12.0.0-alpha.1.26606.107" }, exports) == null,
            "CoreCLR 12 private bootstrap identity accepted");
        Reject(net11 with { RuntimeVersion = "10.0.7" }, exports, "runtime major below the private ABI minimum");
        Reject(net11 with { RuntimeVersion = "" }, exports, "missing runtime version");
        Reject(net11 with { Platform = "macOS" }, exports, "unknown platform");
        Reject(net11 with { Platform = "iOSSimulator" }, exports, "ELF build ID presented as a Mach-O UUID");
        Reject(net11 with { RuntimeBuildId = new string('0', 40) }, exports, "empty runtime build identity");
        Reject(net11 with { DbiBuildId = "XYZ" }, exports, "malformed DBI build identity");
        Reject(net11 with { DacHash = "ABCD" }, exports, "truncated DAC code hash");
        Reject(net11 with { DacBuildId = net11.DbiBuildId }, exports, "DBI substituted for DAC");
        Reject(net11, ["CoreCLRCreateCordbObject3"], "missing DllMain export");
        Reject(net11, ["DllMain"], "missing factory export");
        check(PrivateBootstrapPolicy.SameImages(net11, net11 with { RuntimeVersion = "11.0.26.42528" }),
            "package version stamp and runtime product version bind the same images");
        check(!PrivateBootstrapPolicy.SameImages(net11, net11 with { RuntimeVersion = "12.0.0" }), "reject a different runtime major");
        check(!PrivateBootstrapPolicy.SameImages(net11, net11 with { DbiHash = new string('A', 64) }), "reject a DBI that is not in the deployed package");
        byte[] elf = new byte[140];
        new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1 }.CopyTo(elf, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(18), 62);
        BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(64), 4);
        BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(72), 120);
        BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(96), 20);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(124), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(128), 3);
        "GNU\0"u8.CopyTo(elf.AsSpan(132));
        check(NativeImageIdentity.Read(elf, "Android").BuildId == "00000000",
            "read Android x64 ELF build identity and code hash");
        PackagedRuntime(elf, check);
        foreach (string platform in new[] { "iOSSimulator", "Android", "macOS" })
        {
            foreach (int length in new[] { 0, 3, 32, 63 })
            {
                try { _ = NativeImageIdentity.Read(new byte[length], platform); }
                catch (InvalidDataException) { check(true, $"reject truncated {platform} image ({length} bytes)"); continue; }
                throw new InvalidOperationException("Malformed native image accepted.");
            }
        }
        byte[] image = new byte[236];
        Write(0, 0xfeedfacf);
        Write(4, 0x0100000c);
        Write(16, 3);
        Write(20, 200);
        Write(32, 0x1b); Write(36, 24);
        Write(56, 0x32); Write(60, 24); Write(64, 7);
        Write(80, 0x19); Write(84, 152); Write(144, 1);
        "__text"u8.CopyTo(image.AsSpan(152));
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(192), 4);
        Write(200, 232);
        NativeImageIdentity valid = NativeImageIdentity.Read(image, "iOSSimulator");
        check(valid.BuildId.Length == 32 && valid.CodeHash.Length == 64, "read simulator UUID and signature-independent code hash");
        Write(64, 1);
        RejectImage("reject desktop Mach-O before target activation");
        Write(64, 7); Write(4, 0x01000007);
        RejectImage("reject x64 Mach-O before target activation");
        using var prior = new RemoteLeaseTable<int>(_ => { });
        using var next = new RemoteLeaseTable<int>(_ => { });
        long stale = prior.Add(1), current = next.Add(2);
        check(stale != current, "different connection generations never alias frame handles");
        try { _ = next.Get(stale); }
        catch (InvalidOperationException) { check(true, "stale connection generation rejected"); return; }
        throw new InvalidOperationException("Stale generation accepted.");

        void Reject(PrivateBootstrapIdentity identity, string[] available, string name) =>
            check(PrivateBootstrapPolicy.Validate(identity, available) is { Length: > 0 }, "reject " + name + " before private activation");
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(offset), value);
        void RejectImage(string name)
        {
            try { _ = NativeImageIdentity.Read(image, "iOSSimulator"); }
            catch (InvalidDataException) { check(true, name); return; }
            throw new InvalidOperationException(name + " accepted invalid native image.");
        }
    }

    private static void PackagedRuntime(byte[] elf, Action<bool, string> check)
    {
        string apk = Path.Combine(Path.GetTempPath(), "dncdbg-" + Guid.NewGuid().ToString("N") + ".apk");
        try
        {
            using (ZipArchive zip = ZipFile.Open(apk, ZipArchiveMode.Create))
                foreach (var (name, id) in new[] { ("libcoreclr.so", 1u), ("libmscordbi.so", 2u), ("libmscordaccore.so", 3u) })
                {
                    byte[] image = [.. elf, .. "@(#)Version 12.0.26.60707 @Commit: abc"u8];
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(136), id);
                    using Stream entry = zip.CreateEntry("lib/x86_64/" + name).Open();
                    entry.Write(image);
                }
            PrivateBootstrapIdentity packaged = ApplicationProfiles.PackagedRuntime("android-x64", "Android", "X64", apk);
            check(packaged.RuntimeVersion == "12.0.26.60707" && packaged.RuntimeBuildId == "01000000" &&
                packaged.DbiBuildId == "02000000" && packaged.DacBuildId == "03000000",
                "expected runtime/DBI/DAC identities are read from the deployed APK");
            check(PrivateBootstrapPolicy.SameImages(packaged, packaged with { RuntimeVersion = "12.0.0-alpha.1.26606.107" }),
                "packaged identity matches the identity the launched .NET 12 runtime reports");
            bool rejected = false;
            try { _ = ApplicationProfiles.PackagedRuntime("android-arm64", "Android", "Arm64", apk); }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, "reject an APK without runtime images for the selected ABI");
        }
        finally { File.Delete(apk); }
    }
}
