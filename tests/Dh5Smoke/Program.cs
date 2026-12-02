using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

internal static class Program
{
    private const string ExpectedPluginId = "fc0b3f68-e30d-4d1f-b2ac-4e5d62bb1725";
    private const string ExpectedPluginName = "Alch Reaction Timer";
    private const string ExpectedCompany = "Warned";
    private const string ExpectedAssemblyBase = "VoK.ReactionTimer";
    private const string ExpectedIconResource = "Icon.png";
    private const string ExpectedUpdateSource = "https://github.com/Hagaygur/ReactionTimer/releases/latest/download/plugin.metadata";

    private static readonly string[] ForbiddenAssemblies =
    {
        "System.Windows.Forms",
        "System.Windows.Forms.Primitives",
        "System.Media",
        "System.Windows.Extensions"
    };

    // DH 5 host security verifier constraints (mirrors DungeonHelper.dll 퉧.퉍)
    private static readonly HashSet<string> ForbiddenPInvokes = new(StringComparer.Ordinal)
    {
        "ReadProcessMemory", "WriteProcessMemory", "OpenProcess",
        "VirtualAllocEx", "VirtualProtectEx", "CreateRemoteThread",
        "NtReadVirtualMemory", "NtWriteVirtualMemory",
        "SetWindowsHookExA", "SetWindowsHookExW",
        "LoadLibraryA", "LoadLibraryW", "LoadLibraryExA", "LoadLibraryExW",
        "GetProcAddress"
    };

    private static readonly HashSet<string> ForbiddenSecurityTypes = new(StringComparer.Ordinal)
    {
        "System.Runtime.Loader.AssemblyLoadContext",
        "System.Runtime.InteropServices.NativeLibrary",
        "System.Reflection.Emit.DynamicMethod",
        "System.Reflection.Emit.ILGenerator",
        "System.Reflection.Emit.AssemblyBuilder",
        "System.Reflection.Emit.MethodBuilder",
        "System.Reflection.Emit.TypeBuilder"
    };

    private static readonly HashSet<(string TypeFullName, string MemberName)> ForbiddenSecurityMembers = new()
    {
        ("System.Runtime.InteropServices.Marshal", "GetDelegateForFunctionPointer"),
        ("System.Reflection.Assembly", "Load"),
        ("System.Reflection.Assembly", "LoadFile"),
        ("System.Reflection.Assembly", "LoadFrom"),
        ("System.Reflection.Assembly", "UnsafeLoadFrom")
    };

    private static readonly string[] ForbiddenArchiveFiles =
    {
        "VoK.Sdk.dll",
        "Newtonsoft.Json.dll",
        "log4net.dll",
        "System.Drawing.Common.dll"
    };

    // DH 5 Beta public issuer keys (from DungeonHelper.Common.Trust.IssuerKeys.All)
    private static readonly string[] Dh5IssuerPublicKeysPem =
    {
        """
        -----BEGIN PUBLIC KEY-----
        MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEA/NSKszqyT4VuQ2Wqdv7m
        a/3uzuiWAksb4a4YdGpGY51ERz/nLq6/d9OkPSWgd/EFtuAbrthlTMacX4LvBgW1
        tjMgUnzoa/rV1kz1uYF/vUXGwmaQIdlcGwJ3etM509/0y0PrMYmy4bN6OGo2sFdl
        ERtzKOKIun3c9duqYfSyTCeWZycKPLNbHsMO2eCPc50Gt2clN7h4Tl8kseT9I0cw
        7nNJBtAPOKhAG9CeiPCM6nDaK/h3CVhTy/ATZpScwbI1B8PoU5NwTs2rciM/AHSI
        x98US3nO0A5/rFValMn1WAYEme0PGe9UGY06B1fc9H36c4BmSIvGhmbURLLn2dqI
        0Iv8BpKpqo0rARi2x+8JbIgp46DutuL7GBfluLTGRmAAT+qujlLSgmb2BS95iaxU
        /E6JGpIBtxFsLAJBq1EEuVECz6s6pYwtU4X0Xc+0/SkOB9K959P9ggjx+oTvkzYY
        +pZct8QJ29z36TEkJo2pRNMT5KATrKU//rVvHm68rmmVztp58RcVFVJBe0MjQE85
        WimZMhzimOCpBi8Pe145n9nV3EOeC5wRzX0EE19bEYhpIBOkQnXkw8pp+NJaQmRi
        g+btOCM2BnMlJGvb4zqtqwNfBFrYp75iDNOcF9KY4qYh1OuBZ6i2sckQ4zFpdwda
        Mh0xljf1LIvwH0E14M/zXCcCAwEAAQ==
        -----END PUBLIC KEY-----
        """,
        """
        -----BEGIN PUBLIC KEY-----
        MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEA7NRxqo5aL2dvgiA8EHO7
        ebwFWFmng3XxwkKyDqROB23bQZ8fB+MQgp83r5GRQ+wMG+BAXzfIsVnbXRbQu2xr
        Of0jph3f7VYk/bUIXqumCRgQvpKMNkzTFG8tST3kodIib0oL/RyLxbxZHULy7rLx
        NXMpKPaDprLMdPX4yab3pXVUuG6+Ku10BmJ5ZpEYpTRJdlX3cqWv113BBKh/cmqU
        KEh31Td5bJSTopnTu54I5Yblihr47DgqXCg67krz4v1DxmsZjdU7eREBNvu8u7RE
        HZ7D6FHNXUtAPwVIqUZwrk09rPggWFBjP0/kyY/OcfjEEGRCaPKPFpEit0N+4eRe
        wzXP5cJfZnQMN9JBA0QSqx8jx46MbYRgQAHHxgEYtoGWECG6+bLDPR5rYyuy8vR6
        m2E8S5h9e7NPdA8s0wpo2r4lG25aHzTD2i99gwYpBaiqzXeBMZMz3GEGn8Lfx1fZ
        l+jjKKXrbLPrPhhxi6WgIx7TpeVllReLF8aK1lVWhF+e35VB4lBnFbfTCJXjdtdE
        JQCmESR3yOuCCrckPtyutIZDpTJJEAb5X2cgazDOYiyClZR7xa9BhP1Qtr/rmPFc
        inkikyNrtgzP6hRgD9EsvNmXhrQoSsXJV9oQxhpleCVbDB6E5ZZWc/THZHTm0jjf
        XfR9M5d/QeDiu0A75hOwG/cCAwEAAQ==
        -----END PUBLIC KEY-----
        """,
        """
        -----BEGIN PUBLIC KEY-----
        MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEArHeOe3w5hbuuW2uJUDXx
        8ks9q7GeWRqW56+C84TS8CUFrS7YkI9LUmkyl5ezb6CqWOVmZuuus+X+loKJb6z6
        EPs/19g7Kyoxhhnt0YJ5UOfBiPW9xcR0hUYs7zS3JncFqayHs67QZAvxPg7Qu3QK
        X5w8dWYXvGDYyYc7q0+QKid4AuS3ihGKpIJGBn/gpYcZR8+yLQ+iTP3gZrzeTjuM
        BrFMWCB4NazkBl6Q6b5HyhxDhJTVONfDcLfKg/Vw/Rz9x6Xh22D8rCfyvfR8jlDk
        4VcXS3U25PaYrRBkD6Ucju8LUiO32sZJSXLGhn7BMoRG34nDvrMVlUGyHfAbUQpD
        zHG4+E7tip7Bkq9bHuJvmfFJBrPx+0qrml8ZFlEOuLCuRDJIcgmXa+BznBWgyFLl
        vkJYzrmqExQcySN4ckbXHEeiv/3SpTIqGVWuG/hqhdYdYQvwPv8XY8aGzbAs/8kM
        Evq7Ey3jioSqRB+WakesXeC8TpFM5sNbQxtS3aLo7ScZhNj4Npl2UEzs7tibczmZ
        5UqSUTDH9Qx1cLvVD7LN2DuN7knibwaH42rHU/jfOfg/ZjTRFNqhxvwqDOEI0ynb
        tK1cCjiotJVzuLbIYQFn742Q7KAU96UqQ1ziFYXCpZYBxX2xOeu/6G33VU2M9216
        tnVLJz9H+7Bva0hYkDNjDMMCAwEAAQ==
        -----END PUBLIC KEY-----
        """,
        """
        -----BEGIN PUBLIC KEY-----
        MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAsxBADWLHQH/j38K79WFi
        3HQlyU73gF9iM433UewsK3zoRXMpsRg83n4Ts34TtTne/MobuCWpK78imw/DEZF8
        RZD8zBwe2uTg7whqBST/fX1xc8xofv4NwxXvMm4DivnNsZq1Zk3GiBGxxKjIqntk
        Fw1U1ekpFOdBBuGi+UousOqVDdObAcKdDX1srCUqXOV3uYKNx2btSbVUfXY4Yaha
        Ynnct/aEGWlLQushMfrWx5vihY/150KI36k9RV4SeTdfsfANnAOrn5k/jTUpRMNi
        zyaTCz7LyyaPbeDAOQxCEz/ZL6Csszc4nClvqOaOejKuMlSJ2xbfj0U3GKb8EcRt
        sLC4/XmHcaZ/5i7H02NvGXPribBI/bb7sYssoYpyYuk/Pp4+J8NxiRqjbUCfdGOU
        jUUnnIFQQdiOpu23X2Mp2Dy7DT8e65+tB043k2tTKwbHfHk18vCfTbN+rDjBIPEu
        YurlaAgje3CN4EJrIXt6nE+skeStkVkB7GSbYUbiyZP6hITtPfVUR3LoMLO4NUYx
        tBgvQ13bTdL2J8kMove79BOPZTii9qfzfbmoiM2y6G+QEvHgZylVjrQQ1pwehSbt
        Mw0wrVxFKUO8FFvd2xz4VrzsuRRMXTvSSNGTAHnZIhY1DeWcdXv4HpCwkvPLQoLE
        rftxfNSLLIyzuHvQ1DFmxxECAwEAAQ==
        -----END PUBLIC KEY-----
        """
    };

    private static int _checks;

    private static void Pass(string message)
    {
        ++_checks;
        Console.WriteLine("PASS " + message);
    }

    private static void Fail(string message) => throw new Exception("FAILED: " + message);

    private static void Require(bool condition, string message)
    {
        if (!condition) Fail(message);
        Pass(message);
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: Dh5Smoke <plugin.zip|VoK.ReactionTimer.dll> <dh5-sdk-dir> [--require-signed]");
            return 2;
        }

        string targetPath = Path.GetFullPath(args[0]);
        string sdkDir = Path.GetFullPath(args[1]);
        bool requireSigned = args.Skip(2).Any(a => a.Equals("--require-signed", StringComparison.OrdinalIgnoreCase));
        string sdkDllPath = Path.Combine(sdkDir, "VoK.Sdk.dll");
        if (!File.Exists(targetPath)) Fail("Target not found: " + targetPath);
        if (!File.Exists(sdkDllPath)) Fail("DH 5 VoK.Sdk.dll not found: " + sdkDllPath);

        string tempDir = Path.Combine(Path.GetTempPath(), "dh5-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string dllPath;
            if (targetPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                dllPath = VerifyArchiveAndTrust(targetPath, tempDir, requireSigned);
            }
            else
            {
                if (requireSigned) Fail("--require-signed requires a packaged DH 5 .zip archive.");
                dllPath = targetPath;
                Pass("Running binary and lifecycle verification directly on DLL (unsigned mode)");
            }

            VerifyPeTokensAndReferences(dllPath, sdkDllPath);
            await VerifyIsolatedLoadAndBehaviorAsync(dllPath, sdkDllPath, tempDir);
            Console.WriteLine($"Dh5Smoke: {_checks} checks passed.");
            return 0;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static string VerifyArchiveAndTrust(string zipPath, string extractDir, bool requireSigned)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = archive.Entries.ToList();
        Require(entries.Count > 0, "DH 5 archive is non-empty");

        var byName = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            string name = entry.FullName;
            if (name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("./", StringComparison.Ordinal) ||
                name.StartsWith("/", StringComparison.Ordinal) ||
                name.Contains('\\') ||
                name.Contains("..", StringComparison.Ordinal))
                Fail("Non-canonical or prefixed archive entry: " + name);

            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
                Fail("Forbidden debug/secret artifact in archive: " + name);

            if (ForbiddenArchiveFiles.Contains(Path.GetFileName(name), StringComparer.OrdinalIgnoreCase))
                Fail("Host-provided DLL leaked into archive: " + name);

            using var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            byName[name] = ms.ToArray();
        }
        Pass("Archive root layout canonical with zero leaked host/secret/PDB files");

        Require(byName.ContainsKey($"{ExpectedAssemblyBase}.dll"), $"Archive contains {ExpectedAssemblyBase}.dll at root");
        Require(byName.ContainsKey($"{ExpectedAssemblyBase}.deps.json"), $"Archive contains {ExpectedAssemblyBase}.deps.json at root");
        Require(byName.ContainsKey("plugin.metadata"), "Archive contains plugin.metadata at root");

        using (var metaDoc = JsonDocument.Parse(byName["plugin.metadata"]))
        {
            var root = metaDoc.RootElement;
            Require(root.GetProperty("PluginName").GetString() == ExpectedPluginName, "plugin.metadata PluginName matches");
            Require(root.GetProperty("UpdateSource").GetString() == ExpectedUpdateSource, "plugin.metadata UpdateSource matches release feed URL");
            string? curVer = root.GetProperty("CurrentVersion").GetString();
            Require(!string.IsNullOrWhiteSpace(curVer), "plugin.metadata CurrentVersion present");
            var allowed = root.GetProperty("AllowedVersions");
            Require(allowed.ValueKind == JsonValueKind.Array && allowed.GetArrayLength() >= 1,
                "plugin.metadata AllowedVersions non-empty");
        }

        string entName = $"{ExpectedPluginName}.entitlement";
        string entSigName = $"{ExpectedPluginName}.entitlement.sig";
        string pemName = $"{ExpectedPluginName}.pem";
        string manName = $"{ExpectedPluginName}.manifest";
        string manSigName = $"{ExpectedPluginName}.manifest.sig";

        bool hasSignedArtifacts = byName.ContainsKey(entName) || byName.ContainsKey(manName) || byName.ContainsKey(pemName);
        if (requireSigned && !hasSignedArtifacts)
            Fail("Archive is unsigned, but --require-signed was specified");

        // Extract DLL (and supporting files) for Authenticode + ALC loading
        foreach (var kv in byName)
        {
            string dest = Path.Combine(extractDir, kv.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, kv.Value);
        }
        string extractedDll = Path.Combine(extractDir, $"{ExpectedAssemblyBase}.dll");

        if (hasSignedArtifacts)
        {
            Require(byName.ContainsKey(entName) && byName.ContainsKey(entSigName), "Entitlement and signature present");
            Require(byName.ContainsKey(pemName), "Author public PEM present");
            Require(byName.ContainsKey(manName) && byName.ContainsKey(manSigName), "Manifest and signature present");

            // 1. Verify entitlement against DH 5 public IssuerKeys
            bool entVerified = false;
            foreach (string issuerPem in Dh5IssuerPublicKeysPem)
            {
                using var issuerRsa = RSA.Create();
                issuerRsa.ImportFromPem(issuerPem);
                if (issuerRsa.VerifyData(byName[entName], byName[entSigName], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    entVerified = true;
                    break;
                }
            }
            Require(entVerified, "Entitlement signature verified against DH 5 IssuerKeys");

            string authorFp;
            using (var entDoc = JsonDocument.Parse(byName[entName]))
            {
                var root = entDoc.RootElement;
                Require(string.Equals(root.GetProperty("pluginId").GetString(), ExpectedPluginId, StringComparison.OrdinalIgnoreCase),
                    "Entitlement pluginId matches");
                Require(root.GetProperty("pluginName").GetString() == ExpectedPluginName,
                    "Entitlement pluginName matches");
                authorFp = root.GetProperty("authorKeyFingerprint").GetString() ?? "";
                Require(authorFp.Length == 64, "Entitlement authorKeyFingerprint is 64-char SHA-256 hex");
            }

            // 2. Verify .pem SPKI SHA-256 == authorKeyFingerprint
            using var authorRsa = RSA.Create();
            authorRsa.ImportFromPem(Encoding.UTF8.GetString(byName[pemName]));
            string pemFp = Convert.ToHexString(SHA256.HashData(authorRsa.ExportSubjectPublicKeyInfo()));
            Require(string.Equals(pemFp, authorFp, StringComparison.OrdinalIgnoreCase),
                "Author PEM SPKI SHA-256 matches entitlement authorKeyFingerprint");

            // 3. Verify manifest signature & bidirectional SHA-256 match of all other files
            bool manSigOk = authorRsa.VerifyData(byName[manName], byName[manSigName], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            Require(manSigOk, "Manifest signature verified against author PEM");

            using (var manDoc = JsonDocument.Parse(byName[manName]))
            {
                var root = manDoc.RootElement;
                Require(root.GetProperty("formatVersion").GetInt32() == 1, "Manifest formatVersion is 1");
                Require(root.GetProperty("pluginName").GetString() == ExpectedPluginName, "Manifest pluginName matches");
                var manifestMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var item in root.GetProperty("entries").EnumerateArray())
                {
                    string p = item.GetProperty("path").GetString()!;
                    string h = item.GetProperty("sha256").GetString()!;
                    manifestMap[p] = h;
                }
                var expectedFiles = byName.Keys
                    .Where(k => k != manName && k != manSigName)
                    .OrderBy(k => k, StringComparer.Ordinal)
                    .ToList();
                Require(manifestMap.Count == expectedFiles.Count && expectedFiles.All(manifestMap.ContainsKey),
                    "Manifest covers exact bidirectional set of archive entries");
                foreach (string f in expectedFiles)
                {
                    string actualSha = Convert.ToHexString(SHA256.HashData(byName[f]));
                    if (!string.Equals(actualSha, manifestMap[f], StringComparison.OrdinalIgnoreCase))
                        Fail($"Manifest SHA-256 mismatch for {f}");
                }
                Pass("All manifest entry SHA-256 hashes verified");
            }

            // 4. On Windows: verify Authenticode signature + signer cert SPKI SHA-256 == authorKeyFingerprint
            if (OperatingSystem.IsWindows())
            {
                VerifyWindowsAuthenticode(extractedDll, authorFp);
            }
        }
        else
        {
            Pass("Unsigned archive accepted (no --require-signed flag)");
        }

        return extractedDll;
    }

    private static void VerifyWindowsAuthenticode(string dllPath, string expectedAuthorFp)
    {
        // Verify Authenticode cryptographic digest via WinVerifyTrust (allowing self-signed author cert,
        // matching DH 5's AuthenticodeVerifier behavior) and verify signer certificate SPKI matches entitlement.
#pragma warning disable SYSLIB0057 // CreateFromSignedFile is the built-in Authenticode PE extractor on Windows
        using var signedFileCert = X509Certificate.CreateFromSignedFile(dllPath);
#pragma warning restore SYSLIB0057
        using var cert = X509CertificateLoader.LoadCertificate(signedFileCert.GetRawCertData());
        string signerFp = Convert.ToHexString(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
        Require(string.Equals(signerFp, expectedAuthorFp, StringComparison.OrdinalIgnoreCase),
            "Authenticode signer certificate SPKI SHA-256 matches entitlement authorKeyFingerprint");

        uint status = WinVerifyTrustFile(dllPath);
        // 0 = fully trusted; 0x800B0109 = CERT_E_UNTRUSTEDROOT (expected for self-signed community author certs)
        const uint certEUntrustedRoot = 0x800B0109;
        Require(status == 0 || status == certEUntrustedRoot,
            $"WinVerifyTrust digest valid for self-signed Authenticode (status=0x{status:X8})");
    }

    private static void VerifyPeTokensAndReferences(string dllPath, string sdkDllPath)
    {
        var alc = new IsolatedPluginLoadContext(sdkDllPath, isCollectible: true);
        try
        {
            var sdkAsm = alc.LoadFromAssemblyPath(sdkDllPath);
            var pluginAsm = alc.LoadFromAssemblyPath(dllPath);

            using var fs = File.OpenRead(dllPath);
            using var pe = new PEReader(fs);
            var mr = pe.GetMetadataReader();

            // 1. Check zero forbidden Windows desktop / WinForms / System.Media assembly refs
            var asmRefs = new List<string>();
            foreach (var handle in mr.AssemblyReferences)
            {
                var asmRef = mr.GetAssemblyReference(handle);
                string name = mr.GetString(asmRef.Name);
                asmRefs.Add(name);
                if (ForbiddenAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase))
                    Fail("Forbidden desktop assembly reference found in DH 5 plugin: " + name);
            }
            Pass($"Zero System.Windows.Forms/System.Media references ({asmRefs.Count} clean assembly refs)");

            // 2. Resolve every TypeRef and MemberRef against loaded VoK.Sdk 5.3.0.0 + net10.0 runtime
            var unresolved = new List<string>();
            int typeRefCount = 0;
            foreach (var handle in mr.TypeReferences)
            {
                ++typeRefCount;
                var tr = mr.GetTypeReference(handle);
                string ns = mr.GetString(tr.Namespace);
                string name = mr.GetString(tr.Name);
                string fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                Type? resolved = ResolveTypeRef(mr, handle, alc, sdkAsm, pluginAsm);
                if (resolved is null)
                    unresolved.Add("TypeRef: " + fullName);
            }

            int memberRefCount = 0;
            foreach (var handle in mr.MemberReferences)
            {
                ++memberRefCount;
                var mem = mr.GetMemberReference(handle);
                string memberName = mr.GetString(mem.Name);
                Type? owner = ResolveEntityOwner(mr, mem.Parent, alc, sdkAsm, pluginAsm);
                if (owner is null)
                {
                    // Skip TypeSpec generic instantiations handled by runtime resolver if parent is TypeSpec
                    if (mem.Parent.Kind == HandleKind.TypeSpecification) continue;
                    unresolved.Add($"MemberRef owner unresolved: {memberName}");
                    continue;
                }
                if (!HasMatchingMember(owner, memberName))
                    unresolved.Add($"MemberRef missing: {owner.FullName}.{memberName}");
            }

            if (unresolved.Count > 0)
                Fail("Unresolved PE tokens:\n  " + string.Join("\n  ", unresolved.Take(20)));
            Pass($"All PE tokens resolved ({typeRefCount} TypeRefs, {memberRefCount} MemberRefs, 0 unresolved)");

            // 3. Verify DH 5 host security constraints (matches DungeonHelper.dll 퉧.퉍)
            VerifyDh5SecurityConstraints(mr);
        }
        finally
        {
            // Non-collectible isolated ALC required by DispatchProxy dynamic interface proxy emission.
        }
    }

    private static void VerifyDh5SecurityConstraints(MetadataReader mr)
    {
        var violations = new List<string>();

        foreach (var mh in mr.MethodDefinitions)
        {
            var md = mr.GetMethodDefinition(mh);
            if ((md.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
            var import = md.GetImport();
            string importName = mr.GetString(import.Name);
            string methodName = mr.GetString(md.Name);
            if (ForbiddenPInvokes.Contains(importName) || ForbiddenPInvokes.Contains(methodName))
                violations.Add($"Forbidden P/Invoke: {importName} ({methodName})");
        }

        foreach (var trh in mr.TypeReferences)
        {
            string fullName = GetTypeRefFullName(mr, mr.GetTypeReference(trh));
            if (ForbiddenSecurityTypes.Contains(fullName))
                violations.Add("Forbidden TypeRef: " + fullName);
        }

        foreach (var mrh in mr.MemberReferences)
        {
            var mem = mr.GetMemberReference(mrh);
            if (mem.Parent.Kind != HandleKind.TypeReference) continue;
            string ownerFullName = GetTypeRefFullName(mr, mr.GetTypeReference((TypeReferenceHandle)mem.Parent));
            string memberName = mr.GetString(mem.Name);
            if (ForbiddenSecurityMembers.Contains((ownerFullName, memberName)))
                violations.Add($"Forbidden MemberRef: {ownerFullName}.{memberName}");
        }

        foreach (var cah in mr.CustomAttributes)
        {
            var ca = mr.GetCustomAttribute(cah);
            string? attrTypeName = ResolveAttributeTypeName(mr, ca.Constructor);
            if (attrTypeName == "System.Security.UnverifiableCodeAttribute")
                violations.Add("Unsafe/unverifiable code attribute present: " + attrTypeName);
        }

        if (violations.Count > 0)
            Fail("DH 5 security constraint violation(s):\n  " + string.Join("\n  ", violations));
        Pass("DH 5 security verifier constraints passed (0 forbidden P/Invokes, types, members, or unsafe code)");
    }

    private static string GetTypeRefFullName(MetadataReader mr, TypeReference tr)
    {
        string ns = mr.GetString(tr.Namespace);
        string name = mr.GetString(tr.Name);
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    private static string? ResolveAttributeTypeName(MetadataReader mr, EntityHandle ctor)
    {
        if (ctor.Kind == HandleKind.MemberReference)
        {
            var mem = mr.GetMemberReference((MemberReferenceHandle)ctor);
            if (mem.Parent.Kind == HandleKind.TypeReference)
                return GetTypeRefFullName(mr, mr.GetTypeReference((TypeReferenceHandle)mem.Parent));
            if (mem.Parent.Kind == HandleKind.TypeDefinition)
            {
                var td = mr.GetTypeDefinition((TypeDefinitionHandle)mem.Parent);
                string ns = mr.GetString(td.Namespace);
                string name = mr.GetString(td.Name);
                return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            }
        }
        else if (ctor.Kind == HandleKind.MethodDefinition)
        {
            var md = mr.GetMethodDefinition((MethodDefinitionHandle)ctor);
            var td = mr.GetTypeDefinition(md.GetDeclaringType());
            string ns = mr.GetString(td.Namespace);
            string name = mr.GetString(td.Name);
            return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
        }
        return null;
    }

    private static Type? ResolveTypeRef(MetadataReader mr, TypeReferenceHandle handle, AssemblyLoadContext alc, Assembly sdkAsm, Assembly pluginAsm)
    {
        var tr = mr.GetTypeReference(handle);
        string ns = mr.GetString(tr.Namespace);
        string name = mr.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            var outer = ResolveTypeRef(mr, (TypeReferenceHandle)tr.ResolutionScope, alc, sdkAsm, pluginAsm);
            return outer?.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic);
        }
        string fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
        if (tr.ResolutionScope.Kind == HandleKind.AssemblyReference)
        {
            string asmName = mr.GetString(mr.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name);
            if (asmName == "VoK.Sdk") return sdkAsm.GetType(fullName);
            try
            {
                var asm = alc.LoadFromAssemblyName(new AssemblyName(asmName));
                var t = asm.GetType(fullName);
                if (t is not null) return t;
            }
            catch { }
        }
        return sdkAsm.GetType(fullName) ?? pluginAsm.GetType(fullName) ?? Type.GetType(fullName);
    }

    private static Type? ResolveEntityOwner(MetadataReader mr, EntityHandle parent, AssemblyLoadContext alc, Assembly sdkAsm, Assembly pluginAsm)
    {
        return parent.Kind switch
        {
            HandleKind.TypeReference => ResolveTypeRef(mr, (TypeReferenceHandle)parent, alc, sdkAsm, pluginAsm),
            HandleKind.TypeDefinition => ResolveTypeDef(mr, (TypeDefinitionHandle)parent, pluginAsm),
            _ => null
        };
    }

    private static Type? ResolveTypeDef(MetadataReader mr, TypeDefinitionHandle handle, Assembly pluginAsm)
    {
        var td = mr.GetTypeDefinition(handle);
        string ns = mr.GetString(td.Namespace);
        string name = mr.GetString(td.Name);
        string fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
        return pluginAsm.GetType(fullName);
    }

    private static bool HasMatchingMember(Type owner, string memberName)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        if (memberName is ".ctor" or ".cctor")
            return owner.GetConstructors(flags).Length > 0 || owner.IsValueType;
        if (owner.GetMember(memberName, flags).Length > 0) return true;
        if (owner.IsInterface)
        {
            foreach (var iface in owner.GetInterfaces())
                if (iface.GetMember(memberName, flags).Length > 0) return true;
        }
        return false;
    }

    private static async Task VerifyIsolatedLoadAndBehaviorAsync(string dllPath, string sdkDllPath, string tempDir)
    {
        var alc = new IsolatedPluginLoadContext(sdkDllPath, isCollectible: false);
        try
        {
            var sdkAsm = alc.LoadFromAssemblyPath(sdkDllPath);
            var pluginAsm = alc.LoadFromAssemblyPath(dllPath);

            // 1. Assembly identity & attributes
            var companyAttr = pluginAsm.GetCustomAttribute<AssemblyCompanyAttribute>();
            Require(companyAttr?.Company == ExpectedCompany, $"AssemblyCompany is '{ExpectedCompany}'");

            var iPluginType = sdkAsm.GetType("VoK.Sdk.IPlugin")!;
            var pluginType = pluginAsm.GetTypes().Single(t => t.IsPublic && !t.IsAbstract && iPluginType.IsAssignableFrom(t));
            Pass($"Found VoK.Sdk.IPlugin implementation: {pluginType.FullName}");

            var idAttrType = sdkAsm.GetType("VoK.Sdk.PluginIdAttribute")!;
            var nameAttrType = sdkAsm.GetType("VoK.Sdk.PluginNameAttribute")!;
            var iconAttrType = sdkAsm.GetType("VoK.Sdk.PluginIconAttribute")!;

            var idAttr = pluginType.GetCustomAttribute(idAttrType);
            Require(idAttr is not null && string.Equals(idAttrType.GetProperty("Id")!.GetValue(idAttr)!.ToString(), ExpectedPluginId, StringComparison.OrdinalIgnoreCase),
                $"[PluginId] matches {ExpectedPluginId}");

            var nameAttr = pluginType.GetCustomAttribute(nameAttrType);
            Require(nameAttr is not null && (string?)nameAttrType.GetProperty("Name")!.GetValue(nameAttr) == ExpectedPluginName,
                $"[PluginName] matches '{ExpectedPluginName}'");

            var iconAttr = pluginType.GetCustomAttribute(iconAttrType);
            string? iconRes = iconAttr is not null ? (string?)iconAttrType.GetProperty("ResourceName")!.GetValue(iconAttr) : null;
            Require(iconRes == ExpectedIconResource, $"[PluginIcon] matches '{ExpectedIconResource}'");

            // 2. Verify embedded 36x36 PNG icon (matching DH 5's suffix lookup on [PluginIcon] + AssemblyExtensions.GetResourceBytes)
            string? fullIconResName = pluginAsm.GetManifestResourceNames()
                .FirstOrDefault(n => n.Equals(iconRes, StringComparison.OrdinalIgnoreCase) ||
                                     n.EndsWith("." + iconRes, StringComparison.OrdinalIgnoreCase));
            Require(fullIconResName is not null, $"Embedded manifest resource matching '{iconRes}' found ({fullIconResName})");
            var asmExtType = sdkAsm.GetType("VoK.Sdk.AssemblyExtensions")!;
            var iconBytes = (byte[]?)asmExtType.GetMethod("GetResourceBytes")!.Invoke(null, new object[] { pluginAsm, fullIconResName! });
            Require(iconBytes is { Length: > 24 }, "Embedded Icon.png loaded via VoK.Sdk.AssemblyExtensions.GetResourceBytes");
            VerifyPng36x36(iconBytes!);

            // 3. Instantiate plugin & check WindowVisible round-trip
            var plugin = Activator.CreateInstance(pluginType)!;
            var visProp = iPluginType.GetProperty("WindowVisible")!;
            Require((bool)visProp.GetValue(plugin)! == false, "WindowVisible defaults to false");
            visProp.SetValue(plugin, true);
            Require((bool)visProp.GetValue(plugin)! == true, "WindowVisible toggles to true");
            visProp.SetValue(plugin, false);
            Require((bool)visProp.GetValue(plugin)! == false, "WindowVisible toggles back to false");

            // 4. Mock Initialize + async scan + /alch commands + town suppression + ResetUi + Dispose
            var mockState = new MockDdoState();
            object mockData = DynamicMock.Create(sdkAsm.GetType("VoK.Sdk.Ddo.IDdoGameDataProvider")!, mockState, sdkAsm);
            object mockEvents = DynamicMock.Create(sdkAsm.GetType("VoK.Sdk.Ddo.IDdoEventProvider")!, mockState, sdkAsm);

            string pluginFolder = Path.Combine(tempDir, "plugin-data");
            iPluginType.GetMethod("Initialize")!.Invoke(plugin, new[] { mockData, mockEvents, pluginFolder });
            Pass("IPlugin.Initialize succeeded against mocked VoK.Sdk 5.3.0.0");

            Require(File.Exists(Path.Combine(pluginFolder, "reaction-timer.json")), "Settings file persisted on Initialize");
            Require(mockState.ChatHandler is not null, "/alch chat command registered via OnChatCommand");

            // Trigger deterministic async scan on Dh5TimerEngine (dispose timer first so no queued callback can race _tickRunning)
            var engineProp = pluginType.GetProperty("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var engine = engineProp.GetValue(plugin)!;
            var engineType = engine.GetType();
            var timer = (System.Threading.Timer)engineType.GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
            await timer.DisposeAsync();
            var tickRunningField = engineType.GetField("_tickRunning", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((int)tickRunningField.GetValue(engine)! != 0 && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            var tickMethod = engineType.GetMethod("TickAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            // Force next scan & await TickAsync (with Wave 1 concurrency barrier: InTownAsync awaits GetCurrentCharacterAsync start!)
            mockState.VerifyWave1Concurrency = true;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(mockState.Wave1RanConcurrently,
                "Wave 1 launched InTownAsync() and GetCurrentCharacterAsync() concurrently before awaiting");

            uint[] expectedHydrationIds =
            {
                0x1000BBE1u, 0x1000BD99u, 0x1000BD9Au, 0x1000BD9Bu,
                0x1000BEE5u, 0x1000BD96u, 0x1000BD97u, 0x1000BD98u
            };
            Require(expectedHydrationIds.All(id => mockState.HydratedPropertyIds.Contains(id)),
                $"Wave 2 hydrated all 8 AlchemistPropertyIds via me.UpdateProperties ({mockState.HydratedPropertyIds.Count} IDs)");

            var snap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var view = snap.GetType().GetProperty("View")!.GetValue(snap)!;
            string mode = view.GetType().GetProperty("Mode")!.GetValue(view)!.ToString()!;
            string reaction = view.GetType().GetProperty("Reaction")!.GetValue(view)!.ToString()!;
            string baseStance = view.GetType().GetProperty("BaseStance")!.GetValue(view)!.ToString()!;
            double? remaining = (double?)view.GetType().GetProperty("Remaining")!.GetValue(view);
            int? spCur = (int?)snap.GetType().GetProperty("SpellPointsCurrent")!.GetValue(snap);
            int? spMax = (int?)snap.GetType().GetProperty("SpellPointsMax")!.GetValue(snap);
            int? alchLv = (int?)snap.GetType().GetProperty("AlchemistLevel")!.GetValue(snap);
            string engineStance = snap.GetType().GetProperty("EngineStance")!.GetValue(snap)!.ToString()!;
            string mostRecentPrimer = snap.GetType().GetProperty("MostRecentPrimer")!.GetValue(snap)!.ToString()!;
            string? predictedNextSpike = snap.GetType().GetProperty("PredictedNextSpike")!.GetValue(snap)?.ToString();

            string detail = view.GetType().GetProperty("Detail")!.GetValue(view)?.ToString() ?? "";
            string logPath = Path.Combine(pluginFolder, "reaction-timer.log");
            string logText = File.Exists(logPath) ? File.ReadAllText(logPath).Replace("\r", "").Replace("\n", " | ") : "(no log)";
            Require(mode == "Active" && reaction == "Pyrite" && remaining is > 1 and <= 12,
                $"Async scan detected active Pyrite spike ({remaining:0.0}s remaining via Expiration; got mode={mode}, reaction={reaction}, base={baseStance}, detail='{detail}', sp={spCur}/{spMax}, log='{logText}')");
            Require(baseStance == "Pyrite", "Async scan detected persistent Pyrite Reaction base stance");
            Require(spCur == 1200 && spMax == 2000, "Async scan captured live Spell Points (1200/2000)");
            Require(alchLv == 20 && engineStance == "Pyrite" && mostRecentPrimer == "Crimsonite" && predictedNextSpike == "Orchidium",
                $"Hydrated Alchemist snapshot populated (AlchLv={alchLv}, EngineStance={engineStance}, LastPrimer={mostRecentPrimer}, NextSpike={predictedNextSpike})");
            Require(mockState.GetActiveEffectsCallCount == 1,
                $"Initial character attach called GetActiveEffects() once to seed ({mockState.GetActiveEffectsCallCount})");

            // Verify per-character profile created on first character scan
            string char1ConfigPath = Path.Combine(pluginFolder, "characters", "Cormyr_TestAlch.json");
            Require(File.Exists(char1ConfigPath), "Per-character profile created at characters/Cormyr_TestAlch.json");

            // Verify lock-free ReadSettingsSnapshot returns published settings immediately
            var readSnapMethod = engineType.GetMethod("ReadSettingsSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
            object pubSettings1 = readSnapMethod.Invoke(engine, null)!;
            Require(pubSettings1 is not null, "Lock-free ReadSettingsSnapshot() returned published Settings instance");

            // Test /alch chat commands (including status telemetry & /alch autohide)
            await InvokeChatAsync(mockState, sdkAsm, "status");
            Require(mockState.PrintedLines.Any(l =>
                    l.Contains("PYRITE", StringComparison.OrdinalIgnoreCase) &&
                    l.Contains("Alch Lv: 20", StringComparison.OrdinalIgnoreCase) &&
                    l.Contains("Next Spike: Orchidium", StringComparison.OrdinalIgnoreCase)),
                "/alch status printed Pyrite state, Alch Lv, and predicted next spike");

            await InvokeChatAsync(mockState, sdkAsm, "autohide off");
            var settingsAfterAutoHide = readSnapMethod.Invoke(engine, null)!;
            Require((bool)settingsAfterAutoHide.GetType().GetProperty("AutoHideWhenNotAlchemist")!.GetValue(settingsAfterAutoHide)! == false,
                "/alch autohide off disabled AutoHideWhenNotAlchemist");
            await InvokeChatAsync(mockState, sdkAsm, "autohide on");
            settingsAfterAutoHide = readSnapMethod.Invoke(engine, null)!;
            Require((bool)settingsAfterAutoHide.GetType().GetProperty("AutoHideWhenNotAlchemist")!.GetValue(settingsAfterAutoHide)! == true,
                "/alch autohide on re-enabled AutoHideWhenNotAlchemist");

            await InvokeChatAsync(mockState, sdkAsm, "warn 3.5");
            var settingsAfterWarn = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            Require(Math.Abs((double)settingsAfterWarn.GetType().GetProperty("WarningSeconds")!.GetValue(settingsAfterWarn)! - 3.5) < 0.001,
                "/alch warn 3.5 persisted WarningSeconds in memory");

            await InvokeChatAsync(mockState, sdkAsm, "hud donut");
            var settingsAfterHud = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            Require(settingsAfterHud.GetType().GetProperty("HudMode")!.GetValue(settingsAfterHud)!.ToString() == "RadialDonut",
                "/alch hud donut switched HUD mode to RadialDonut");

            // Test all 3 DDO Material Dark themes via /alch theme
            foreach (var (cmdArg, expectedTheme) in new[] { ("cannith", "CannithArcane"), ("feywild", "FeywildTwilight"), ("eberron", "EberronGold") })
            {
                await InvokeChatAsync(mockState, sdkAsm, "theme " + cmdArg);
                var ts = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
                Require(ts.GetType().GetProperty("Theme")!.GetValue(ts)!.ToString() == expectedTheme,
                    $"/alch theme {cmdArg} persisted {expectedTheme}");
            }

            // Default Quick Re-Spike (bar=0, slot=0, did=0) must NOT invoke hotbar or action until configured
            await InvokeChatAsync(mockState, sdkAsm, "respike");
            Require(mockState.LastHotbarInvoke is null && mockState.LastActionInvoke is null,
                "Unconfigured default Quick Re-Spike safely declined InvokeHotbar/InvokeAction");

            // Test ScanForPrimerSpells() across hotbars (2-hop Usage_Usable_m_didAction, ItemIid/ShortcutType==18 exclusion, name fallback) and spellbook (2-hop Spell_Master)
            const int expectedOuterCrimsoniteDid = 0x70032B37;
            const int expectedOuterCeruleiteDid = 0x70032B30;
            var scanMethod = engineType.GetMethod("ScanForPrimerSpells", BindingFlags.Instance | BindingFlags.NonPublic)!;
            object primerScan = scanMethod.Invoke(engine, null)!;
            object? detRed = primerScan.GetType().GetProperty("Crimsonite")!.GetValue(primerScan);
            object? detYel = primerScan.GetType().GetProperty("Gildleaf")!.GetValue(primerScan);
            object? detBlu = primerScan.GetType().GetProperty("Ceruleite")!.GetValue(primerScan);
            Require(detRed is not null &&
                    (int)detRed.GetType().GetProperty("SpellDid")!.GetValue(detRed)! == expectedOuterCrimsoniteDid &&
                    (string)detRed.GetType().GetProperty("SpellName")!.GetValue(detRed)! == "Vial of Venom" &&
                    detYel is not null &&
                    (int)detYel.GetType().GetProperty("Bar")!.GetValue(detYel)! == 3 &&
                    (int)detYel.GetType().GetProperty("Slot")!.GetValue(detYel)! == 5 &&
                    detBlu is not null &&
                    (int)detBlu.GetType().GetProperty("Bar")!.GetValue(detBlu)! == 3 &&
                    (int)detBlu.GetType().GetProperty("Slot")!.GetValue(detBlu)! == 4 &&
                    (int)detBlu.GetType().GetProperty("SpellDid")!.GetValue(detBlu)! == expectedOuterCeruleiteDid &&
                    (string)detBlu.GetType().GetProperty("SpellName")!.GetValue(detBlu)! == "Stiffen Skin",
                "ScanForPrimerSpells resolved 2-hop Spell_Master (0x70032B37->0x70032B52) & Usage_Usable_m_didAction while excluding hotbar ItemIid!=0 and ShortcutType==18");

            // Configure stance-aware 3-primer Quick Re-Spike (Ceruleite B3S4, Gildleaf B3S5, Crimsonite outer SpellDid 0x70032B37) + Hotkey Ctrl+Shift+R
            settingsAfterHud = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            settingsAfterHud.GetType().GetProperty("QuickRespikeEnabled")!.SetValue(settingsAfterHud, true);
            settingsAfterHud.GetType().GetProperty("CeruleiteBar")!.SetValue(settingsAfterHud, 3);
            settingsAfterHud.GetType().GetProperty("CeruleiteSlot")!.SetValue(settingsAfterHud, 4);
            settingsAfterHud.GetType().GetProperty("GildleafBar")!.SetValue(settingsAfterHud, 3);
            settingsAfterHud.GetType().GetProperty("GildleafSlot")!.SetValue(settingsAfterHud, 5);
            settingsAfterHud.GetType().GetProperty("CrimsoniteSpellDid")!.SetValue(settingsAfterHud, expectedOuterCrimsoniteDid);
            settingsAfterHud.GetType().GetProperty("QuickRespikeHotkey")!.SetValue(settingsAfterHud, "Ctrl+Shift+R");
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { settingsAfterHud });

            // 1. Pyrite stance -> Ceruleite hotbar (0-based 2, 3)
            mockState.LastHotbarInvoke = null;
            mockState.LastActionInvoke = null;
            await InvokeChatAsync(mockState, sdkAsm, "respike");
            Require(mockState.LastHotbarInvoke == (2u, 3u), "Pyrite stance Quick Re-Spike invoked Ceruleite hotbar (bar 2, slot 3)");

            // 2. Orchidium stance (via authoritative engine property overriding string-matched Pyrite) -> Gildleaf hotbar (0-based 2, 4)
            mockState.EngineOrange = false;
            mockState.EnginePurple = true;
            mockState.EngineGreen = false;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            var orchSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var orchView = orchSnap.GetType().GetProperty("View")!.GetValue(orchSnap)!;
            Require(orchView.GetType().GetProperty("BaseStance")!.GetValue(orchView)!.ToString() == "Orchidium",
                "Authoritative engine stance (Orchidium) overrode string-matched base stance");
            mockState.LastHotbarInvoke = null;
            await InvokeChatAsync(mockState, sdkAsm, "respike");
            Require(mockState.LastHotbarInvoke == (2u, 4u), "Orchidium stance Quick Re-Spike invoked Gildleaf hotbar (bar 2, slot 4)");

            // 3. Verdanite stance -> Crimsonite outer selector spell DID via InvokeAction(0x70032B37, 0x100001)
            mockState.EngineOrange = false;
            mockState.EnginePurple = false;
            mockState.EngineGreen = true;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            mockState.LastHotbarInvoke = null;
            mockState.LastActionInvoke = null;
            await InvokeChatAsync(mockState, sdkAsm, "respike");
            Require(mockState.LastActionInvoke == ((uint)expectedOuterCrimsoniteDid, 0x100001UL),
                "Verdanite stance Quick Re-Spike invoked outer selector Crimsonite Spell DID 0x70032B37 via InvokeAction");

            // 3b. Proactive DH5 Cooldown Spec readiness check on Quick Re-Spike:
            // 0x70032B52 (Spell_Master of 0x70032B37) exposes CooldownTimer1 (0x10001DCA) via IUInt32Property-only -> 0x1000F101u.
            Require(mockState.HydratedPropertyIds.Contains(0x1000F101u),
                "1s hydration automatically included configured primer cooldown timer property 0x1000F101u (via IUInt32Property 0x10001DCA)");
            mockState.CrimsoniteCooldownExpiry = 1005.5;
            mockState.ServerTimestamp = 1000.0;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            mockState.LastHotbarInvoke = null;
            mockState.LastActionInvoke = null;
            var tryInvokeMethod = engineType.GetMethod("TryInvokeQuickRespike", BindingFlags.Instance | BindingFlags.NonPublic)!;
            object?[] cdArgs = new object?[] { null };
            bool blockedOnCd = (bool)tryInvokeMethod.Invoke(engine, cdArgs)!;
            string cdMsg = (string)(cdArgs[0] ?? "");
            Require(!blockedOnCd && mockState.LastActionInvoke is null &&
                    cdMsg.Contains("Crimsonite Quick Re-Spike on cooldown", StringComparison.Ordinal) &&
                    cdMsg.Contains("5.5s", StringComparison.Ordinal),
                $"Quick Re-Spike blocked cooling-down Crimsonite primer cleanly ({cdMsg})");

            // With distinct ready generic fallback configured, Quick Re-Spike falls back to generic Bar 5 Slot 2
            var withFallback = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            withFallback.GetType().GetProperty("QuickRespikeBar")!.SetValue(withFallback, 5);
            withFallback.GetType().GetProperty("QuickRespikeSlot")!.SetValue(withFallback, 2);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { withFallback });
            mockState.LastHotbarInvoke = null;
            mockState.LastActionInvoke = null;
            object?[] fbArgs = new object?[] { null };
            bool fellBackOk = (bool)tryInvokeMethod.Invoke(engine, fbArgs)!;
            Require(fellBackOk && mockState.LastHotbarInvoke == (4u, 1u) && mockState.LastActionInvoke is null,
                $"Quick Re-Spike fell back to ready generic hotbar (Bar 5, Slot 2) while primary Crimsonite was on cooldown ({fbArgs[0]})");

            // Once serverTimestamp passes expiry (1005.6 > 1005.5), primary Crimsonite invokes cleanly again
            mockState.ServerTimestamp = 1005.6;
            mockState.LastHotbarInvoke = null;
            mockState.LastActionInvoke = null;
            object?[] readyArgs = new object?[] { null };
            bool readyOk = (bool)tryInvokeMethod.Invoke(engine, readyArgs)!;
            Require(readyOk && mockState.LastActionInvoke == ((uint)expectedOuterCrimsoniteDid, 0x100001UL),
                "Quick Re-Spike resumed primary Crimsonite invocation immediately once server cooldown expired");
            mockState.CrimsoniteCooldownExpiry = 0.0;

            // 3c. Mid-session scanner fallbacks (empty GetSpellbooks + ItemIid!=0 0x100011AF hotbar + Enhancements SLA 0x10005CFD->active Feat + GetCharacterBuildDataAsync 0x10001529/0x100012E8/0x100011AD)
            mockState.UseMidSessionFallbackScenario = true;
            var scanAsyncMethod = engineType.GetMethod("ScanForPrimerSpellsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var scanTask = (Task)scanAsyncMethod.Invoke(engine, null)!;
            await scanTask;
            object midScan = scanTask.GetType().GetProperty("Result")!.GetValue(scanTask)!;
            object? midRed = midScan.GetType().GetProperty("Crimsonite")!.GetValue(midScan);
            object? midYel = midScan.GetType().GetProperty("Gildleaf")!.GetValue(midScan);
            object? midBlu = midScan.GetType().GetProperty("Ceruleite")!.GetValue(midScan);
            Require(midRed is not null &&
                    (int)midRed.GetType().GetProperty("Bar")!.GetValue(midRed)! == 2 &&
                    (int)midRed.GetType().GetProperty("Slot")!.GetValue(midRed)! == 1 &&
                    (int)midRed.GetType().GetProperty("SpellDid")!.GetValue(midRed)! == 0x70040001 &&
                    (string)midRed.GetType().GetProperty("SpellName")!.GetValue(midRed)! == "Multivial of Acid",
                "ScanForPrimerSpellsAsync detected ItemIid!=0 hotbar vial via 0x100011AF (Spell) & 0x0000011C (Name)");
            Require(midYel is not null &&
                    (int)midYel.GetType().GetProperty("SpellDid")!.GetValue(midYel)! == 0x70040101 &&
                    (string)midYel.GetType().GetProperty("Source")!.GetValue(midYel)! == "enhancement",
                "ScanForPrimerSpellsAsync detected Enhancement SLA via 0x10005CFD->0x10001809->0x1000354D->0x100011CB and preserved outer active Feat DID 0x70040101");
            Require(midBlu is not null &&
                    (int)midBlu.GetType().GetProperty("SpellDid")!.GetValue(midBlu)! == 0x70040200 &&
                    (string)midBlu.GetType().GetProperty("Source")!.GetValue(midBlu)! == "build",
                "ScanForPrimerSpellsAsync skipped non-Alchemist ItemIid!=0 'Goldskin Potion' (3099) and fell back to GetCharacterBuildDataAsync (0x10001529/0x100012E8) + 0x100011AD Spell_Array");

            // 3d. Live .dat SLA cooldown precedence: active SLA Feat (0x70040101) & wrapper (0x70040100) preserve SLA Timer1 (0x1000BEE9)
            // instead of clobbering with GrantedSpell's Spell_Master Timer1 (0x1000BE89), while inheriting shared Timer2/Timer3 (0x10001DCE/0x10001DCF).
            var resolveCdMethod = engineType.GetMethod("ResolveCooldownTimerPropertyIds", BindingFlags.Instance | BindingFlags.NonPublic)!;
            uint[] slaTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70040101u })!;
            uint[] wrapperTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70040100u })!;
            Require(slaTimers.SequenceEqual(new uint[] { 0x1000BEE9u, 0x10001DCEu, 0x10001DCFu }) &&
                    wrapperTimers.SequenceEqual(new uint[] { 0x1000BEE9u, 0x10001DCEu, 0x10001DCFu }),
                "ResolveCooldownTimerPropertyIds preserved SLA Timer1 (0x1000BEE9) over spellbook Timer1 (0x1000BE89) while inheriting shared Timer2/Timer3");

            // 3e. Multi-selector spells: Spell_Selector (0x10002CB1) -> Spell_Master & Spell_Choice_Array (0x10002CB2) -> choices -> Spell_Master
            uint[] foxTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70032F68u })!;
            uint[] evoSelTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70032B82u })!;
            uint[] resistTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70005E2Bu })!;
            uint[] arrChoiceTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70005E2Eu })!;
            uint[] slaWithSelectorTimers = (uint[])resolveCdMethod.Invoke(engine, new object[] { 0x70040150u })!;
            Require(foxTimers.SequenceEqual(new uint[] { 0x1000BEE1u, 0x10001DCEu, 0x10001DCFu }) &&
                    evoSelTimers.SequenceEqual(new uint[] { 0x1000BEE1u, 0x10001DCEu, 0x10001DCFu }),
                "ResolveCooldownTimerPropertyIds resolved Spell_Selector (0x10002CB1) -> Spell_Master timers for 0x70032F68 & 0x70032B82");
            Require(resistTimers.SequenceEqual(new uint[] { 0x1000AAA1u, 0x1000AAA2u, 0x1000AAA3u }) &&
                    arrChoiceTimers.SequenceEqual(new uint[] { 0x1000AAA1u, 0x1000AAA2u, 0x1000AAA3u }),
                "ResolveCooldownTimerPropertyIds resolved Spell_Choice_Array (0x10002CB2) directly and via Spell_Array (0x100011AD) for 0x70005E2B & 0x70005E2E");
            Require(slaWithSelectorTimers.SequenceEqual(new uint[] { 0x1000BEE9u, 0x10001DCEu, 0x10001DCFu }),
                "ResolveCooldownTimerPropertyIds never clobbers active SLA Timer1 (0x1000BEE9) when Spell_Selector/Spell_Choice_Array also exist");

            mockState.UseMidSessionFallbackScenario = false;
            Require(mockState.HotbarChangeHandler is not null, "Engine subscribed to OnHotbarChange for dirty-flag hotbar refresh");
            Require(mockState.HotbarUsageHandler is not null, "Engine subscribed to OnHotbarUsage for passive cooldown timer learning");
            object hbChangeArgs = Activator.CreateInstance(sdkAsm.GetType("VoK.Sdk.Ddo.HotbarChangeArgs")!, 2u, 3u)!;
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;

            // Verify LookupTargetActionDid prioritizes live hotbar slot ReferenceDid after OnHotbarChange when both (Bar, Slot) and SpellDid are populated,
            // and steady-state lookups make 0 extra GetHotbarMap() calls until OnHotbarChange fires again!
            var lookupTargetMethod = engineType.GetMethod("LookupTargetActionDid", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int hbCallsBefore = mockState.GetHotbarMapCallCount;
            uint resolvedHotbarDid = (uint)lookupTargetMethod.Invoke(engine, new object[] { 3, 4, 0x70032B37 })!;
            int hbCallsAfterFirst = mockState.GetHotbarMapCallCount;
            uint resolvedHotbarDidCached = (uint)lookupTargetMethod.Invoke(engine, new object[] { 3, 4, 0x70032B37 })!;
            Require(resolvedHotbarDid == 0x70032B30u && resolvedHotbarDidCached == 0x70032B30u &&
                    hbCallsAfterFirst == hbCallsBefore + 1 && mockState.GetHotbarMapCallCount == hbCallsAfterFirst,
                "OnHotbarChange refreshed hotbar map once and LookupTargetActionDid prioritized live hotbar slot ReferenceDid (0x70032B30) with 0 steady-state GetHotbarMap() polling");

            // 3f. Hotbar ItemIid > 0 && ReferenceDid == 0 item/clicky resolution, direct WeeniePropertyCollection timer seeding, caching & hydration
            mockState.EnableV124HotbarSlots = true;
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;
            var itemSettings = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            itemSettings.GetType().GetProperty("CrimsoniteBar")!.SetValue(itemSettings, 4);
            itemSettings.GetType().GetProperty("CrimsoniteSlot")!.SetValue(itemSettings, 1); // ItemIid=0xCAFE0001 -> UsageUsableAction 0x70055002 -> Timer1 0x1000F201
            itemSettings.GetType().GetProperty("CrimsoniteSpellDid")!.SetValue(itemSettings, 0);
            itemSettings.GetType().GetProperty("QuickRespikeBar")!.SetValue(itemSettings, 4);
            itemSettings.GetType().GetProperty("QuickRespikeSlot")!.SetValue(itemSettings, 2); // ItemIid=0xCAFE0002 -> WeenieId 0x70055010 direct WeeniePropertyCollection Timer1 0x1000F202
            itemSettings.GetType().GetProperty("QuickRespikeSpellDid")!.SetValue(itemSettings, 0);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { itemSettings });

            mockState.HydratedPropertyIds.Clear();
            mockState.GetEntityAsyncCallCount = 0;
            mockState.ItemClickyCooldownExpiry = 1007.0;
            mockState.ServerTimestamp = 1000.0;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            int entityCallsAfterTick1 = mockState.GetEntityAsyncCallCount;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(entityCallsAfterTick1 == 2 && mockState.GetEntityAsyncCallCount == 2 &&
                    mockState.HydratedPropertyIds.Contains(0x1000F201u) &&
                    mockState.HydratedPropertyIds.Contains(0x1000F202u),
                $"Hotbar ItemIid>0 && ReferenceDid==0 resolved via GetEntityAsync once (cached, calls={mockState.GetEntityAsyncCallCount}) and hydrated both UsageUsableAction (0x1000F201) and direct WeeniePropertyCollection (0x1000F202) timers");

            mockState.LastHotbarInvoke = null;
            object?[] itemFallbackArgs = new object?[] { null };
            bool itemFellBack = (bool)tryInvokeMethod.Invoke(engine, itemFallbackArgs)!;
            string itemFbMsg = (string)(itemFallbackArgs[0] ?? "");
            Require(itemFellBack && mockState.LastHotbarInvoke == (3u, 1u) &&
                    itemFbMsg.Contains("Crimsonite on cooldown (7.0s)", StringComparison.Ordinal),
                $"Hotbar item/clicky detected Crimsonite cooldown (7.0s) and fell back to ready generic item clicky ({itemFbMsg})");

            // Now clear generic fallback -> cooling-down Crimsonite item/clicky must be blocked cleanly
            itemSettings.GetType().GetProperty("QuickRespikeBar")!.SetValue(itemSettings, 0);
            itemSettings.GetType().GetProperty("QuickRespikeSlot")!.SetValue(itemSettings, 0);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { itemSettings });
            mockState.LastHotbarInvoke = null;
            object?[] itemCdArgs = new object?[] { null };
            bool itemBlocked = (bool)tryInvokeMethod.Invoke(engine, itemCdArgs)!;
            string itemCdMsg = (string)(itemCdArgs[0] ?? "");
            Require(!itemBlocked && mockState.LastHotbarInvoke is null &&
                    itemCdMsg.Contains("Crimsonite Quick Re-Spike on cooldown", StringComparison.Ordinal) &&
                    itemCdMsg.Contains("7.0s", StringComparison.Ordinal),
                $"Hotbar item/clicky Quick Re-Spike blocked cleanly while on cooldown ({itemCdMsg})");
            mockState.ItemClickyCooldownExpiry = 0.0;

            // Transient login-tick null from GetEntityAsync must NOT negative-cache 0u:
            // Bar 4 Slot 3 (ItemIid=0xCAFE0003) returns null on tick 1, resolves on tick 2, and makes 0 calls on tick 3.
            // Ghost Bar 4 Slot 4 (ItemIid=0xCAFE0099) always returns null and stops polling after <= 5 attempts!
            mockState.FailFirstGetEntityForCafe0003 = true;
            itemSettings.GetType().GetProperty("CrimsoniteBar")!.SetValue(itemSettings, 4);
            itemSettings.GetType().GetProperty("CrimsoniteSlot")!.SetValue(itemSettings, 3);
            itemSettings.GetType().GetProperty("QuickRespikeBar")!.SetValue(itemSettings, 4);
            itemSettings.GetType().GetProperty("QuickRespikeSlot")!.SetValue(itemSettings, 4);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { itemSettings });
            mockState.GetEntityAsyncCallCount = 0;
            mockState.HydratedPropertyIds.Clear();
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!; // Tick 1: 0xCAFE0003 transient null, 0xCAFE0099 null (2 calls)
            int callsTick1 = mockState.GetEntityAsyncCallCount;
            mockState.HydratedPropertyIds.Clear();
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!; // Tick 2: 0xCAFE0003 retries & resolves 0x70055002 -> 0x1000F201; 0xCAFE0099 null (4 calls)
            int callsTick2 = mockState.GetEntityAsyncCallCount;
            bool resolvedAfterTransientNull = mockState.HydratedPropertyIds.Contains(0x1000F201u);
            for (int extraTick = 0; extraTick < 5; extraTick++)
            {
                engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
                await (Task)tickMethod.Invoke(engine, null)!;
            }
            int callsAfterCap = mockState.GetEntityAsyncCallCount;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(callsTick1 == 2 && callsTick2 == 4 && resolvedAfterTransientNull &&
                    callsAfterCap == 7 && mockState.GetEntityAsyncCallCount == 7,
                $"Transient null GetEntityAsync retried & resolved on tick 2 (0x1000F201 hydrated), cached with 0 steady-state calls, and capped ghost-slot retries at 5 (total calls={mockState.GetEntityAsyncCallCount})");

            // 3g. Passive post-cast UpdateAsync cooldown timer learning fallback when static .dat timers are empty
            var learnSettings = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            learnSettings.GetType().GetProperty("CrimsoniteBar")!.SetValue(learnSettings, 6);
            learnSettings.GetType().GetProperty("CrimsoniteSlot")!.SetValue(learnSettings, 1); // ReferenceDid=0x70066001 (0 static .dat timers)
            learnSettings.GetType().GetProperty("CrimsoniteSpellDid")!.SetValue(learnSettings, 0);
            learnSettings.GetType().GetProperty("QuickRespikeBar")!.SetValue(learnSettings, 0);
            learnSettings.GetType().GetProperty("QuickRespikeSlot")!.SetValue(learnSettings, 0);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { learnSettings });
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;

            mockState.HydratedPropertyIds.Clear();
            mockState.UpdateAsyncCallCount = 0;
            mockState.LearnedTimerActiveAfterUpdate = false;
            mockState.LearnedCooldownExpiry = 1008.0;
            mockState.ServerTimestamp = 1000.0;
            object usageSlot = DynamicMock.CreateCustom(sdkAsm.GetType("VoK.Sdk.Ddo.IHotbarSlot")!, (mi, _) => mi.Name switch
            {
                "get_Bar" => 5u,
                "get_Slot" => 0u,
                "get_ItemIid" => 0UL,
                "get_ReferenceDid" => 0x70066001u,
                "get_ShortcutType" => 1u,
                _ => null
            });
            await (Task)mockState.HotbarUsageHandler!.DynamicInvoke(usageSlot)!;
            var learnDeadline = DateTime.UtcNow.AddSeconds(3);
            while (mockState.UpdateAsyncCallCount == 0 && DateTime.UtcNow < learnDeadline)
                await Task.Delay(25);
            await Task.Delay(50); // allow probe to finish caching learned timer
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(mockState.UpdateAsyncCallCount >= 1 &&
                    mockState.HydratedPropertyIds.Contains(0x1000F301u) &&
                    !mockState.HydratedPropertyIds.Contains(0x00001234u) &&
                    !mockState.HydratedPropertyIds.Contains(0x10005678u) &&
                    !mockState.HydratedPropertyIds.Contains(0x1000F398u) &&
                    !mockState.HydratedPropertyIds.Contains(0x1000F399u),
                $"Post-cast UpdateAsync learned 0x1000F301 while rejecting 0x10005678 stat/coord, 0x00001234 metric, <=0.05s, and >3600s outliers (UpdateAsync calls={mockState.UpdateAsyncCallCount})");

            mockState.LastHotbarInvoke = null;
            object?[] learnCdArgs = new object?[] { null };
            bool learnBlocked = (bool)tryInvokeMethod.Invoke(engine, learnCdArgs)!;
            string learnCdMsg = (string)(learnCdArgs[0] ?? "");
            Require(!learnBlocked && mockState.LastHotbarInvoke is null &&
                    learnCdMsg.Contains("8.0s", StringComparison.Ordinal),
                $"Learned post-cast cooldown timer blocked cooling-down Quick Re-Spike ({learnCdMsg})");

            // Verify PropertyMaster PropertyType == 13 learning (even without 'CooldownTimer' substring) + OnHotbarChange probe cancellation
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;
            mockState.UseMockPropertyMaster = true;
            mockState.UpdateAsyncCallCount = 0;
            mockState.LearnedTimerActiveAfterUpdate = false;
            mockState.LearnedCooldownExpiry = 1006.0;
            mockState.ServerTimestamp = 1000.0;
            // Launch probe then immediately fire OnHotbarChange -> cancelled probe must NOT leak into _learnedCooldownTimers
            await (Task)mockState.HotbarUsageHandler!.DynamicInvoke(usageSlot)!;
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;
            await Task.Delay(360);
            mockState.HydratedPropertyIds.Clear();
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(mockState.UpdateAsyncCallCount == 0 && !mockState.HydratedPropertyIds.Contains(0x1000F302u),
                "OnHotbarChange cancelled in-flight post-cast learn probe with 0 stale timer leaks");

            // Now let PropertyMaster PropertyType == 13 probe complete cleanly -> learns 0x1000F302 ('Timer_Spell_Custom') and rejects 0x10005678 (PropertyType == 5)
            await (Task)mockState.HotbarUsageHandler!.DynamicInvoke(usageSlot)!;
            var pmLearnDeadline = DateTime.UtcNow.AddSeconds(3);
            while (mockState.UpdateAsyncCallCount == 0 && DateTime.UtcNow < pmLearnDeadline)
                await Task.Delay(25);
            await Task.Delay(50);
            mockState.HydratedPropertyIds.Clear();
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(mockState.HydratedPropertyIds.Contains(0x1000F302u) &&
                    !mockState.HydratedPropertyIds.Contains(0x10005678u),
                "Post-cast UpdateAsync learned PropertyMaster PropertyType==13 timer (0x1000F302 'Timer_Spell_Custom') and rejected PropertyType==5 stat (0x10005678)");
            mockState.UseMockPropertyMaster = false;

            // Restore Crimsonite settings to expectedOuterCrimsoniteDid for subsequent hotkey & character-swap checks
            mockState.EnableV124HotbarSlots = false;
            mockState.LearnedTimerActiveAfterUpdate = false;
            mockState.LearnedCooldownExpiry = 0.0;
            await (Task)mockState.HotbarChangeHandler!.DynamicInvoke(hbChangeArgs)!;
            var restoredSettings = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            restoredSettings.GetType().GetProperty("CrimsoniteBar")!.SetValue(restoredSettings, 0);
            restoredSettings.GetType().GetProperty("CrimsoniteSlot")!.SetValue(restoredSettings, 0);
            restoredSettings.GetType().GetProperty("CrimsoniteSpellDid")!.SetValue(restoredSettings, expectedOuterCrimsoniteDid);
            restoredSettings.GetType().GetProperty("QuickRespikeBar")!.SetValue(restoredSettings, 5);
            restoredSettings.GetType().GetProperty("QuickRespikeSlot")!.SetValue(restoredSettings, 2);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { restoredSettings });

            // Test KeyDown/KeyUp rising-edge hotkey dispatch, Win+Key/KeyUp rejection, and capture suppression
            Require(mockState.KeyDownHandler is not null && mockState.KeyUpHandler is not null,
                "Engine subscribed to KeyDown and KeyUp for QuickRespikeHotkey");
            mockState.ActionInvokeCount = 0;
            await InvokeKeyAsync(mockState.KeyDownHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: true, isDown: true);
            await InvokeKeyAsync(mockState.KeyDownHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: false, isDown: false);
            Require(mockState.ActionInvokeCount == 0, "Hotkey KeyDown rejected Win+Key chord and KeyUp-flagged event");
            await InvokeKeyAsync(mockState.KeyDownHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: false, isDown: true);
            await InvokeKeyAsync(mockState.KeyDownHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: false, isDown: true); // repeat ignored
            Require(mockState.ActionInvokeCount == 1, "Hotkey KeyDown fired once on rising edge and ignored key repeat");
            await InvokeKeyAsync(mockState.KeyUpHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: false, isDown: false);
            engineType.GetField("HotkeyCaptureActive", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, true);
            await InvokeKeyAsync(mockState.KeyDownHandler!, sdkAsm, 0x52, ctrl: true, shift: true, alt: false, win: false, isDown: true);
            Require(mockState.ActionInvokeCount == 1, "Hotkey dispatch suppressed while HotkeyCaptureActive is true");
            engineType.GetField("HotkeyCaptureActive", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, false);

            // Test InTownAsync() == true suppression
            mockState.InTown = true;
            mockState.ActiveSpikePresent = false;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            var townSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var townView = townSnap.GetType().GetProperty("View")!.GetValue(townSnap)!;
            Require(townView.GetType().GetProperty("Mode")!.GetValue(townView)!.ToString() == "Paused" &&
                    (bool)townView.GetType().GetProperty("InTown")!.GetValue(townView)! &&
                    (long)townView.GetType().GetProperty("Alarm")!.GetValue(townView)! == 0L,
                "InTownAsync() == true suppressed expiry alarm and entered calm town-paused state");

            // Verify 0 steady-state GetActiveEffects() polling across multiple ticks + event-driven Express/Update/Suppress + negative ApplicationTimestamp
            Require(mockState.GetActiveEffectsCallCount == 1,
                $"Steady-state 1s hydration ticks made 0 extra GetActiveEffects() calls (total={mockState.GetActiveEffectsCallCount})");
            Require(mockState.EffectExpressHandler is not null && mockState.EffectSuppressHandler is not null && mockState.EffectUpdateHandler is not null,
                "Engine subscribed to OnEffectExpress, OnEffectSuppress, and OnEffectUpdateDuration");

            mockState.InTown = false;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            // Suppress initial seeded spike (EffectId=51) via event
            await (Task)mockState.EffectSuppressHandler!.DynamicInvoke(51)!;
            await (Task)tickMethod.Invoke(engine, null)!;
            var afterSuppressSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var afterSuppressView = afterSuppressSnap.GetType().GetProperty("View")!.GetValue(afterSuppressSnap)!;
            Require(afterSuppressView.GetType().GetProperty("Mode")!.GetValue(afterSuppressView)!.ToString() == "Expired",
                "OnEffectSuppress transitioned tracked spike to Expired without GetActiveEffects() polling");

            // Express new spike with negative ApplicationTimestamp elapsed offset (-3.5s) without calling GetServerTimestamp()
            int serverTsBeforeExpress = mockState.GetServerTimestampCallCount;
            await InvokeEffectExpressAsync(mockState.EffectExpressHandler!, sdkAsm, effectId: 77, effectDid: 2002, duration: 12f, appTimestamp: -3.5d);
            await (Task)tickMethod.Invoke(engine, null)!;
            var negExpressSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var negExpressView = negExpressSnap.GetType().GetProperty("View")!.GetValue(negExpressSnap)!;
            double? negExpressRem = (double?)negExpressView.GetType().GetProperty("Remaining")!.GetValue(negExpressView);
            Require(negExpressView.GetType().GetProperty("Mode")!.GetValue(negExpressView)!.ToString() == "Active" &&
                    negExpressRem is > 6.5 and <= 8.6 &&
                    mockState.GetServerTimestampCallCount == serverTsBeforeExpress,
                $"OnEffectExpress applied negative ApplicationTimestamp (-3.5s -> {negExpressRem:0.00}s left) with 0 GetServerTimestamp() calls");

            // Positive ApplicationTimestamp must NEVER subtract GetServerTimestamp()
            await InvokeEffectExpressAsync(mockState.EffectExpressHandler!, sdkAsm, effectId: 78, effectDid: 2002, duration: 12f, appTimestamp: 987654.0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            var posExpressSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var posExpressView = posExpressSnap.GetType().GetProperty("View")!.GetValue(posExpressSnap)!;
            double? posExpressRem = (double?)posExpressView.GetType().GetProperty("Remaining")!.GetValue(posExpressView);
            Require(posExpressRem is > 10.5 and <= 12.0 && mockState.GetServerTimestampCallCount == serverTsBeforeExpress,
                $"OnEffectExpress ignored positive ApplicationTimestamp ({posExpressRem:0.00}s left) with 0 GetServerTimestamp() calls");

            // UpdateDuration & Suppress via events
            await InvokeEffectUpdateAsync(mockState.EffectUpdateHandler!, sdkAsm, effectId: 78, originalDuration: 12f, remainingSeconds: 5, isPaused: false);
            await (Task)tickMethod.Invoke(engine, null)!;
            var updatedSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var updatedView = updatedSnap.GetType().GetProperty("View")!.GetValue(updatedSnap)!;
            double? updatedRem = (double?)updatedView.GetType().GetProperty("Remaining")!.GetValue(updatedView);
            Require(updatedRem is > 3.5 and <= 5.05, $"OnEffectUpdateDuration updated remaining time ({updatedRem:0.00}s) event-driven");
            Require(mockState.GetActiveEffectsCallCount == 1,
                $"Event-driven Express/Update/Suppress made 0 steady-state GetActiveEffects() calls (total={mockState.GetActiveEffectsCallCount})");

            // Explicit RequestEffectRescan triggers exactly 1 GetActiveEffects() call, then returns to 0 steady-state polling
            engineType.GetMethod("RequestEffectRescan", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null);
            await (Task)tickMethod.Invoke(engine, null)!;
            int afterManualRescan = mockState.GetActiveEffectsCallCount;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            Require(afterManualRescan == 2 && mockState.GetActiveEffectsCallCount == 2,
                $"Manual RequestEffectRescan() ran 1 scan (2) and returned to 0 steady-state polling ({mockState.GetActiveEffectsCallCount})");

            // Test character swap to sparse non-Alchemist (0x1000BBE1 omitted on live hydrated entity -> AlchemistLevel==0)
            mockState.CharacterId = 0x100002UL;
            mockState.EntityName = ""; // force Wave 2 concurrent GetCurrentCharacterNameAsync fallback
            mockState.CharacterName = "AltBard";
            mockState.OmitAlchemistLevelProperty = true; // real DDO sparse property table omits 0x1000BBE1 for non-Alchemists
            mockState.EngineOrange = false;
            mockState.EnginePurple = false;
            mockState.EngineGreen = false;
            mockState.InTown = false;
            mockState.ActiveSpikePresent = false;
            mockState.IncludeBaseStanceEffect = false;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;

            var bardSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            var bardView = bardSnap.GetType().GetProperty("View")!.GetValue(bardSnap)!;
            int? bardAlchLv = (int?)bardSnap.GetType().GetProperty("AlchemistLevel")!.GetValue(bardSnap);
            string bardMode = bardView.GetType().GetProperty("Mode")!.GetValue(bardView)!.ToString()!;
            Require(bardAlchLv == 0 && bardMode == "Waiting",
                $"Sparse non-Alchemist (0x1000BBE1 omitted after clean hydration) resolved to AlchLv={bardAlchLv}, Mode={bardMode}");

            var presType = pluginAsm.GetType("VoK.ReactionTimer.HudPresentation")!;
            var shouldAutoHide = presType.GetMethod("ShouldAutoHideHud", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            var modeEnumType = pluginAsm.GetType("VoK.ReactionTimer.TimerMode")!;
            bool hideIdleNonAlch = (bool)shouldAutoHide.Invoke(null, new object?[] { true, true, bardAlchLv, Enum.Parse(modeEnumType, "Waiting"), false, false })!;
            bool showActiveNonAlch = (bool)shouldAutoHide.Invoke(null, new object?[] { true, true, bardAlchLv, Enum.Parse(modeEnumType, "Active"), false, false })!;
            bool showIdleAlch = (bool)shouldAutoHide.Invoke(null, new object?[] { true, true, 1, Enum.Parse(modeEnumType, "Waiting"), false, false })!;
            Require(hideIdleNonAlch && !showActiveNonAlch && !showIdleAlch,
                "AutoHideWhenNotAlchemist hides idle HUD when sparse 0x1000BBE1 resolves to 0 and shows when >=1 or Active");

            // Failed hydration must leave AlchemistLevel == null (never auto-hide prematurely on transient SDK failure)
            mockState.ThrowOnUpdateProperties = true;
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;
            var failedHydrateSnap = engineType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            int? failedAlchLv = (int?)failedHydrateSnap.GetType().GetProperty("AlchemistLevel")!.GetValue(failedHydrateSnap);
            Require(failedAlchLv is null, "Failed UpdateProperties hydration keeps AlchemistLevel null (never auto-hides prematurely)");
            mockState.ThrowOnUpdateProperties = false;

            // Empty-effects character startup checks cap at 3 GetActiveEffects() calls, then 0 steady-state polling
            int beforeEmptyCapTest = mockState.GetActiveEffectsCallCount;
            for (int emptyTick = 0; emptyTick < 5; emptyTick++)
            {
                engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
                await (Task)tickMethod.Invoke(engine, null)!;
            }
            int emptyCapDelta = mockState.GetActiveEffectsCallCount - beforeEmptyCapTest;
            Require(emptyCapDelta <= 1 && mockState.GetActiveEffectsCallCount <= 5,
                $"Empty-effects character stopped startup GetActiveEffects() checks at <=3 total (delta over 5 ticks={emptyCapDelta}, total={mockState.GetActiveEffectsCallCount})");

            // Prior character's pending save was flushed before switching to AltBard
            using (var char1Doc = JsonDocument.Parse(File.ReadAllText(char1ConfigPath)))
            {
                Require(char1Doc.RootElement.GetProperty("CrimsoniteSpellDid").GetInt32() == expectedOuterCrimsoniteDid,
                    "Pending save flushed to characters/Cormyr_TestAlch.json on character swap");
            }
            string char2ConfigPath = Path.Combine(pluginFolder, "characters", "Cormyr_AltBard.json");
            Require(File.Exists(char2ConfigPath), "Second character profile created at characters/Cormyr_AltBard.json");

            // Test ResetUi() and ClientFrameStep()
            iPluginType.GetMethod("ClientFrameStep")!.Invoke(plugin, null);
            bool resetOk = (bool)iPluginType.GetMethod("ResetUi")!.Invoke(plugin, null)!;
            Require(resetOk, "ResetUi() returned true");

            // Queue debounced save on AltBard, then log out -> verify AltBard flushed AND shared root reloaded without profile bleed
            var bardSettings = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            bardSettings.GetType().GetProperty("WarningSeconds")!.SetValue(bardSettings, 4.2);
            bardSettings.GetType().GetProperty("HudOpacity")!.SetValue(bardSettings, 0.65);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { bardSettings });

            mockState.CharacterId = 0UL; // logout to character select
            engineType.GetField("_nextScan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, 0d);
            await (Task)tickMethod.Invoke(engine, null)!;

            using (var char2Doc = JsonDocument.Parse(File.ReadAllText(char2ConfigPath)))
            {
                double savedWarn = char2Doc.RootElement.GetProperty("WarningSeconds").GetDouble();
                Require(Math.Abs(savedWarn - 4.2) < 0.001,
                    $"Logout synchronously flushed pending save to characters/Cormyr_AltBard.json (WarningSeconds={savedWarn:0.0})");
            }

            var postLogoutSettings = readSnapMethod.Invoke(engine, null)!;
            double postLogoutWarn = (double)postLogoutSettings.GetType().GetProperty("WarningSeconds")!.GetValue(postLogoutSettings)!;
            double postLogoutOpacity = (double)postLogoutSettings.GetType().GetProperty("HudOpacity")!.GetValue(postLogoutSettings)!;
            string postLogoutKey = (string)engineType.GetProperty("ActiveCharacterKey", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
            Require(string.IsNullOrEmpty(postLogoutKey) && Math.Abs(postLogoutWarn - 2.0) < 0.001 && Math.Abs(postLogoutOpacity - 0.90) < 0.001,
                $"Logout reloaded shared root profile (ActiveCharacterKey='{postLogoutKey}', WarningSeconds={postLogoutWarn:0.0}, HudOpacity={postLogoutOpacity:0.00})");

            // Save a root setting at character select and immediately Dispose() -> verify Dispose() flushes root without AltBard bleed
            var rootEdit = engineType.GetMethod("GetSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, null)!;
            rootEdit.GetType().GetProperty("RespikeAlertSeconds")!.SetValue(rootEdit, 7);
            engineType.GetMethod("SaveSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(engine, new[] { rootEdit });

            iPluginType.GetMethod("Dispose")!.Invoke(plugin, null);
            Require(mockState.ChatRemoved, "Dispose() cleanly unregistered /alch command and stopped worker");

            string rootConfigPath = Path.Combine(pluginFolder, "reaction-timer.json");
            using (var rootDoc = JsonDocument.Parse(File.ReadAllText(rootConfigPath)))
            {
                int rootAlert = rootDoc.RootElement.GetProperty("RespikeAlertSeconds").GetInt32();
                double rootWarn = rootDoc.RootElement.GetProperty("WarningSeconds").GetDouble();
                int rootRedDid = rootDoc.RootElement.GetProperty("CrimsoniteSpellDid").GetInt32();
                Require(rootAlert == 7 && Math.Abs(rootWarn - 2.0) < 0.001 && rootRedDid == 0,
                    $"Dispose() flushed root reaction-timer.json cleanly without character bleed (Alert={rootAlert}, Warn={rootWarn:0.0}, RedDid={rootRedDid})");
            }

            // 5. Verify zero-jitter tabular active countdown layout in Dh5ReactionTimerUi across 12.0 -> 0.1
            VerifyZeroJitterHudLayout(pluginAsm);

            // 6. Live Steam DDO .dat verification when client_gamelogic.dat is installed locally
            VerifyLiveDdoDatCooldownTimers(pluginAsm, sdkAsm, tempDir);
        }
        finally
        {
            // Non-collectible isolated ALC required by DispatchProxy dynamic interface proxy emission.
        }
    }

    private static void VerifyZeroJitterHudLayout(Assembly pluginAsm)
    {
        const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var uiType = pluginAsm.GetType("VoK.ReactionTimer.Dh5ReactionTimerUi")!;
        var viewType = pluginAsm.GetType("VoK.ReactionTimer.TimerView")!;
        var modeType = pluginAsm.GetType("VoK.ReactionTimer.TimerMode")!;
        var reactionType = pluginAsm.GetType("VoK.ReactionTimer.Reaction")!;
        var settingsType = pluginAsm.GetType("VoK.ReactionTimer.Settings")!;
        var presType = pluginAsm.GetType("VoK.ReactionTimer.HudPresentation")!;

        var measureTabular = uiType.GetMethod("MeasureTabularMetrics", staticFlags)!;
        var measurePill = uiType.GetMethod("MeasureCompactPillLayout", staticFlags)!;
        var measureDonut = uiType.GetMethod("MeasureRadialDonut", staticFlags)!;
        var computeRadialOrigin = uiType.GetMethod("ComputeRadialCountdownOrigin", staticFlags)!;
        var computeDotOffset = uiType.GetMethod("ComputeCountdownDotOffsetX", staticFlags)!;
        var countdownPrefix = uiType.GetMethod("CountdownPrefix", staticFlags)!;
        var textMethod = presType.GetMethod("Text", staticFlags)!;

        // Realistic proportional font metrics where narrow digits ('1'), wide curved digits ('8'),
        // and '.' have distinct widths AND flat vs curved digits differ in vertical height.
        static Vector2 ProportionalMeasure(float px, string text)
        {
            float scale = px / 28f;
            float w = 0f;
            float h = 28f * scale;
            foreach (char c in text)
            {
                w += c switch
                {
                    '1' => 10.0f * scale,
                    '4' or '7' => 14.5f * scale,
                    '0' or '2' or '3' or '5' or '6' or '8' or '9' => 18.0f * scale,
                    '.' => 5.5f * scale,
                    '~' => 16.5f * scale,
                    ' ' => 7.0f * scale,
                    _ => 15.0f * scale
                };
                if (c is '0' or '2' or '3' or '6' or '8' or '9')
                    h = MathF.Max(h, 29.4f * scale);
            }
            return new Vector2(w, h);
        }

        const int fontPx = 28;
        Func<string, Vector2> measureAtFont = s => ProportionalMeasure(fontPx, s);
        Func<float, string, Vector2> measureHint = (px, s) => ProportionalMeasure(px, s);
        object metrics = measureTabular.Invoke(null, new object[] { measureAtFont })!;

        int numPx = (int)MathF.Round(Math.Clamp(fontPx * 0.95f, 12f, 96f));
        Func<string, Vector2> measureAtNum = s => ProportionalMeasure(numPx, s);
        object numMetrics = measureTabular.Invoke(null, new object[] { measureAtNum })!;

        object settings = Activator.CreateInstance(settingsType)!;
        var activeMode = Enum.Parse(modeType, "Active");
        var pyrite = Enum.Parse(reactionType, "Pyrite");

        double[] ticks = { 12.0, 11.9, 11.1, 10.0, 9.9, 9.1, 8.8, 4.7, 2.0, 1.1, 0.1 };
        Vector2 vpSize = new(1920f, 1080f);
        float padX = Math.Max(12f, fontPx * 0.42f);
        float glyphW = Math.Max(12f, fontPx * 0.56f) + Math.Max(6f, fontPx * 0.22f);

        Vector2? firstPillSize = null;
        Vector2? firstPillMin = null;
        float? firstPillDotX = null;

        Vector2? firstDonutSize = null;
        Vector2? firstDonutOrigin = null;
        float? firstDonutDotX = null;

        foreach (double rem in ticks)
        {
            object view = Activator.CreateInstance(viewType, activeMode, pyrite, rem, 12d, false, 1L, "")!;
            string text = (string)textMethod.Invoke(null, new object[] { view, false })!;

            Vector2 pillSize = (Vector2)measurePill.Invoke(null, new object?[]
            {
                fontPx, text, view, false, settings, false, null, true, false, metrics, measureAtFont, measureHint
            })!;
            Vector2 pillMin = new(MathF.Round(0.5f * Math.Max(0f, vpSize.X - pillSize.X)), 0f);
            string prefix = (string)countdownPrefix.Invoke(null, new object[] { view, false })!;
            float pillDotX = pillMin.X + padX + glyphW + measureAtFont(prefix).X +
                             (float)computeDotOffset.Invoke(null, new object[] { rem, false, metrics })!;

            if (firstPillSize is null)
            {
                firstPillSize = pillSize;
                firstPillMin = pillMin;
                firstPillDotX = pillDotX;
            }
            else if (pillSize != firstPillSize.Value || pillMin != firstPillMin!.Value || MathF.Abs(pillDotX - firstPillDotX!.Value) > 0.001f)
            {
                Fail($"DH 5 CompactPill jitter at {rem:0.0}s: size {firstPillSize} -> {pillSize}, min {firstPillMin} -> {pillMin}, dotX {firstPillDotX} -> {pillDotX}");
            }

            Vector2 donutSize = (Vector2)measureDonut.Invoke(null, new object?[] { fontPx, null, true, false })!;
            Vector2 donutMin = new(MathF.Round(0.5f * Math.Max(0f, vpSize.X - donutSize.X)), 0f);
            float diameter = Math.Clamp(fontPx * 3.1f, 84f, 240f);
            Vector2 center = new(donutMin.X + donutSize.X * 0.5f, donutMin.Y + 10f + diameter * 0.5f);
            Vector2 numOrigin = (Vector2)computeRadialOrigin.Invoke(null, new object[] { center, rem, false, numMetrics })!;
            float donutDotX = numOrigin.X + (float)computeDotOffset.Invoke(null, new object[] { rem, false, numMetrics })!;

            if (firstDonutSize is null)
            {
                firstDonutSize = donutSize;
                firstDonutOrigin = numOrigin;
                firstDonutDotX = donutDotX;
            }
            else if (donutSize != firstDonutSize.Value || numOrigin != firstDonutOrigin!.Value || MathF.Abs(donutDotX - firstDonutDotX!.Value) > 0.001f)
            {
                Fail($"DH 5 RadialDonut jitter at {rem:0.0}s: size {firstDonutSize} -> {donutSize}, origin {firstDonutOrigin} -> {numOrigin}, dotX {firstDonutDotX} -> {donutDotX}");
            }
        }

        Vector2 baselinePill = firstPillSize!.Value;
        Vector2 baselineDonut = firstDonutSize!.Value;

        // Also check estimated '~' stability (12.0 -> 0.1) and >=100s 3-column stability (120.0 -> 100.1)
        Vector2 est12 = (Vector2)measurePill.Invoke(null, new object?[]
        {
            fontPx, "PYRITE  ~12.0", Activator.CreateInstance(viewType, activeMode, pyrite, 12.0d, 12d, true, 1L, "")!,
            false, settings, false, null, true, false, metrics, measureAtFont, measureHint
        })!;
        Vector2 est01 = (Vector2)measurePill.Invoke(null, new object?[]
        {
            fontPx, "PYRITE  ~0.1", Activator.CreateInstance(viewType, activeMode, pyrite, 0.1d, 12d, true, 1L, "")!,
            false, settings, false, null, true, false, metrics, measureAtFont, measureHint
        })!;
        Require(est12 == est01 && est12.X > baselinePill.X,
            $"DH 5 estimated '~' countdown preserves 0 px jitter across 12.0 -> 0.1 ({est12.X}x{est12.Y})");

        Vector2 long120 = (Vector2)measurePill.Invoke(null, new object?[]
        {
            fontPx, "PYRITE  120.0", Activator.CreateInstance(viewType, activeMode, pyrite, 120.0d, 120d, false, 1L, "")!,
            false, settings, false, null, true, false, metrics, measureAtFont, measureHint
        })!;
        Vector2 long100 = (Vector2)measurePill.Invoke(null, new object?[]
        {
            fontPx, "PYRITE  100.1", Activator.CreateInstance(viewType, activeMode, pyrite, 100.1d, 120d, false, 1L, "")!,
            false, settings, false, null, true, false, metrics, measureAtFont, measureHint
        })!;
        Require(long120 == long100 && long120.X > baselinePill.X,
            $"DH 5 >=100s 3-column countdown preserves 0 px jitter across 120.0 -> 100.1 ({long120.X}x{long120.Y})");

        // Verify RenderHeaderStrip fixed badge column width & LiveViewForRender 60-240 FPS smooth depletion interpolation
        var computeHeaderCol = uiType.GetMethod("ComputeHeaderBadgeColumnWidth", staticFlags)!;
        float headerColW = (float)computeHeaderCol.Invoke(null, new object[] { metrics, measureAtFont })!;
        Require(headerColW >= baselinePill.X - 60f && headerColW > 0f,
            $"DH 5 RenderHeaderStrip fixed badge column ({headerColW:0}px) eliminates SameLine proportional-digit twitch");

        var liveForRender = presType.GetMethod("LiveViewForRender", staticFlags)!;
        object activeWithEnd = Activator.CreateInstance(viewType, activeMode, pyrite, 10.0d, 12d, false, 1L, "Reaction Spike")!;
        viewType.GetProperty("ActiveEndMonotonic")!.SetValue(activeWithEnd, 110.0d);
        object frameA = liveForRender.Invoke(null, new object[] { activeWithEnd, 100.016d })!;
        object frameB = liveForRender.Invoke(null, new object[] { activeWithEnd, 100.032d })!;
        double remA = ((double?)viewType.GetProperty("Remaining")!.GetValue(frameA))!.Value;
        double remB = ((double?)viewType.GetProperty("Remaining")!.GetValue(frameB))!.Value;
        Require(remA > remB && Math.Abs((remA - remB) - 0.016) < 0.001,
            $"LiveViewForRender interpolates smoothly at 60-240 FPS ({remA:0.000}s -> {remB:0.000}s)");

        Pass($"DH 5 CompactPill ({baselinePill.X}x{baselinePill.Y}) & RadialDonut ({baselineDonut.X}x{baselineDonut.Y}) exhibit 0 px jitter across 11 ticks (12.0 -> 0.1)");

        // Verify RadialDonut primerHint containment (zero left/right bleed!) + viewport clamping + inner-hole inscribed chord fit
        var measureDonutLayout = uiType.GetMethod("MeasureRadialDonutLayout", staticFlags)!;
        var computeInnerFit = uiType.GetMethod("ComputeRadialInnerFit", staticFlags)!;
        var safeChordMethod = uiType.GetMethod("SafeCircleChordWidth", staticFlags)!;
        var fitterType = pluginAsm.GetType("VoK.ReactionTimer.DynamicTextFitter")!;
        var tabularMetricsType = uiType.GetNestedType("TabularMetrics", BindingFlags.NonPublic | BindingFlags.Public)!;

        foreach (int testPx in new[] { 12, 16, 24, 28, 36, 56, 120 })
        {
            foreach (string hint in new[] { "CAST CERULEITE", "CAST CRIMSONITE", "CAST GILDLEAF" })
            {
                Vector2 hintSz = ProportionalMeasure(Math.Max(11f, testPx * 0.42f), hint);
                Vector2 box = (Vector2)measureDonutLayout.Invoke(null, new object?[] { testPx, hint, true, false, vpSize, measureHint })!;
                if (box.X < hintSz.X + 16f)
                    Fail($"RadialDonut primerHint '{hint}' at {testPx}px would bleed outside box ({hintSz.X:0.1}px > box {box.X:0.1}px)");
                Vector2 narrowBox = (Vector2)measureDonutLayout.Invoke(null, new object?[] { testPx, hint, true, false, new Vector2(180f, 300f), measureHint })!;
                if (narrowBox.X > 180f - 16f || narrowBox.Y > 300f - 16f)
                    Fail($"RadialDonut overflowed narrow viewport 180x300 at {testPx}px: {narrowBox}");
            }
        }
        Pass("RadialDonut MeasureRadialDonutLayout contains primerHint with 0 bleed across 12..120px and clamps to narrow viewports");

        // Verify RadialDonut inner-hole fit keeps SPIKE!/PAUSE/READY/TOWN and countdowns strictly inside inner circle chord
        object innerFitter = Activator.CreateInstance(fitterType)!;
        var measureAtPxDel = (Func<float, string, Vector2>)ProportionalMeasure;
        var getMetricsDelType = typeof(Func<,>).MakeGenericType(typeof(float), tabularMetricsType);
        var getMetricsHelper = typeof(Program).GetMethod(nameof(BuildMetricsDelegate), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(tabularMetricsType)
            .Invoke(null, new object[] { measureTabular, measureAtPxDel })!;

        foreach (int testPx in new[] { 12, 20, 28, 42, 56, 84, 120, 160 })
        {
            float d = Math.Clamp(testPx * 3.1f, 84f, 240f);
            foreach (string centerLabel in new[] { "SPIKE!", "PAUSE", "READY", "TOWN", "ERR" })
            {
                fitterType.GetMethod("Clear")!.Invoke(innerFitter, null);
                object fit = computeInnerFit.Invoke(null, new object?[]
                {
                    d, testPx, true, false, null, false, centerLabel, "PAUSED", innerFitter, measureAtPxDel, getMetricsHelper
                })!;
                float innerR = (float)fit.GetType().GetProperty("InnerHoleRadius")!.GetValue(fit)!;
                float numW = (float)fit.GetType().GetProperty("NumWidth")!.GetValue(fit)!;
                float numH = (float)fit.GetType().GetProperty("NumHeight")!.GetValue(fit)!;
                float numOffY = (float)fit.GetType().GetProperty("NumOffsetY")!.GetValue(fit)!;
                float tagW = (float)fit.GetType().GetProperty("TagWidth")!.GetValue(fit)!;
                float tagH = (float)fit.GetType().GetProperty("TagHeight")!.GetValue(fit)!;
                float tagOffY = (float)fit.GetType().GetProperty("TagOffsetY")!.GetValue(fit)!;
                float numMaxDy = MathF.Max(MathF.Abs(numOffY), MathF.Abs(numOffY + numH));
                float numChord = (float)safeChordMethod.Invoke(null, new object[] { innerR, MathF.Min(innerR * 0.92f, numMaxDy) })!;
                if (numW > numChord + 2.5f)
                    Fail($"RadialDonut center '{centerLabel}' at {testPx}px (d={d:0}) overflowed inner chord ({numW:0.1} > {numChord:0.1})");
                float tagChord = (float)safeChordMethod.Invoke(null, new object[] { innerR, MathF.Min(innerR * 0.92f, tagOffY + tagH) })!;
                if (tagW > tagChord + 2.5f)
                    Fail($"RadialDonut tag 'PAUSED' at {testPx}px (d={d:0}) overflowed inner chord ({tagW:0.1} > {tagChord:0.1})");
            }

            // Tabular countdown zero-jitter across 11 ticks inside radial hole
            fitterType.GetMethod("Clear")!.Invoke(innerFitter, null);
            float? firstInnerNumPx = null;
            foreach (double rem in ticks)
            {
                object fit = computeInnerFit.Invoke(null, new object?[]
                {
                    d, testPx, true, true, rem, false, "", "PYR", innerFitter, measureAtPxDel, getMetricsHelper
                })!;
                float numPxVal = (float)fit.GetType().GetProperty("NumPx")!.GetValue(fit)!;
                if (firstInnerNumPx is null) firstInnerNumPx = numPxVal;
                else if (MathF.Abs(numPxVal - firstInnerNumPx.Value) > 1e-4f)
                    Fail($"RadialDonut inner tabular NumPx jittered at {testPx}px / {rem:0.0}s: {firstInnerNumPx.Value} -> {numPxVal}");
            }
        }
        Pass("RadialDonut ComputeRadialInnerFit fits SPIKE!/PAUSE/READY/TOWN/PAUSED and countdowns strictly inside inner hole with 0 jitter across 12..160px");

        // Verify 2-digit Bar (10..20) & Slot (10) stepper column widths never clip at 100% / 150% / 200% DPI
        var stepperColMethod = uiType.GetMethod("ComputeTwoDigitStepperColumnWidth", staticFlags)!;
        foreach (var (dpiName, twoDigitW, frameH, innerSpacing, framePad) in new[]
        {
            ("100% DPI", 14f, 23f, 4f, 8f),
            ("150% DPI", 21f, 35f, 6f, 12f),
            ("200% DPI", 28f, 46f, 8f, 16f)
        })
        {
            float colW = (float)stepperColMethod.Invoke(null, new object[] { twoDigitW, frameH, innerSpacing, framePad, 92f })!;
            float minNeeded = twoDigitW + (frameH * 2f) + (innerSpacing * 2f) + (framePad * 2f) + 12f;
            if (colW < minNeeded || colW < 108f)
                Fail($"2-digit stepper column too narrow at {dpiName}: got {colW:0.1}px, need >= {MathF.Max(108f, minNeeded):0.1}px");
        }
        Pass("RenderPrimerRow 2-digit Bar (10..20) & Slot (10) stepper columns fit cleanly at 100%/150%/200% DPI");
    }

    private static void VerifyLiveDdoDatCooldownTimers(Assembly pluginAsm, Assembly sdkAsm, string tempDir)
    {
        const string steamDdoDir = @"C:\Steam\steamapps\common\Dungeons and Dragons Online";
        if (!File.Exists(Path.Combine(steamDdoDir, "client_gamelogic.dat")))
        {
            Console.WriteLine("INFO Skipping live DDO .dat check (Steam DDO client_gamelogic.dat not present on this host).");
            return;
        }
        string dh5RuntimeLog4Net = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DungeonHelper", "current", "log4net.dll");
        string sdkDirLog4Net = Path.Combine(Path.GetDirectoryName(sdkAsm.Location) ?? "", "log4net.dll");
        if (!File.Exists(dh5RuntimeLog4Net) && !File.Exists(sdkDirLog4Net))
        {
            Console.WriteLine("INFO Skipping live DDO .dat check (DH 5 runtime log4net.dll not present on this host).");
            return;
        }

        var pmFactoryType = sdkAsm.GetType("VoK.Sdk.Properties.PropertyMasterFactory")!;
        var getPmMethod = pmFactoryType.GetMethod("GetPropertyMaster", new[] { typeof(string) })!;
        object? pm = getPmMethod.Invoke(null, new object[] { steamDdoDir });
        Require(pm is not null, "Loaded live Steam DDO PropertyMaster from C:\\Steam\\steamapps\\common\\Dungeons and Dragons Online");

        try
        {
            var pmType = sdkAsm.GetType("VoK.Sdk.Properties.IPropertyMaster")!;
            var getPropCol = pmType.GetMethod("GetPropertyCollection", new[] { typeof(uint) })!;

            var mockState = new MockDdoState();
            object mockEvents = DynamicMock.Create(sdkAsm.GetType("VoK.Sdk.Ddo.IDdoEventProvider")!, mockState, sdkAsm);
            object liveData = DynamicMock.CreateCustom(sdkAsm.GetType("VoK.Sdk.Ddo.IDdoGameDataProvider")!, (mi, a) => mi.Name switch
            {
                "get_PropertyMaster" => pm,
                "GetWeenieProperties" when a is { Length: 1 } =>
                    getPropCol.Invoke(pm, new object[] { (uint)a[0]! }),
                _ => null
            });

            var engineType = pluginAsm.GetType("VoK.ReactionTimer.Dh5TimerEngine")!;
            string datFolder = Path.Combine(tempDir, "live-dat-engine");
            Directory.CreateDirectory(datFolder);
            object engine = Activator.CreateInstance(engineType, liveData, mockEvents, datFolder)!;
            try
            {
                var getPropDef = pmType.GetMethod("GetPropertyDefinition", new[] { typeof(uint) })!;
                var propDefType = sdkAsm.GetType("VoK.Sdk.Properties.IPropertyDefinition")!;
                var propTypeGetter = propDefType.GetProperty("PropertyType")!;
                var resolveCd = engineType.GetMethod("ResolveCooldownTimerPropertyIds", BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (var (did, label) in new (uint Did, string Label)[]
                {
                    (0x70032F68u, "Greater Evolution - Fox"),
                    (0x70032B82u, "Greater Evolution selector"),
                    (0x70005E2Bu, "Resist Energy")
                })
                {
                    uint[] timers = (uint[])resolveCd.Invoke(engine, new object[] { did })!;
                    string hex = string.Join(", ", timers.Select(t => $"0x{t:X8}"));
                    bool allType13 = timers.All(tid =>
                    {
                        object? def = getPropDef.Invoke(pm, new object[] { tid });
                        return def is not null && (uint)propTypeGetter.GetValue(def)! == 13u;
                    });
                    Require(timers.Length == 3 && allType13,
                        $"Live DDO .dat resolved all 3 PropertyType==13 cooldown timers for 0x{did:X8} ({label}): [{hex}]");
                }

                uint[] liveSlaTimers = (uint[])resolveCd.Invoke(engine, new object[] { 0x70032CAEu })!;
                Require(liveSlaTimers.Length >= 1 && liveSlaTimers[0] == 0x1000BEE9u,
                    $"Live DDO .dat preserved active Alchemist SLA Timer1 0x1000BEE9 for 0x70032CAE ([{string.Join(", ", liveSlaTimers.Select(t => $"0x{t:X8}"))}])");
            }
            finally
            {
                ((IDisposable)engine).Dispose();
            }
        }
        finally
        {
            pmFactoryType.GetMethod("Dispose", Type.EmptyTypes)?.Invoke(null, null);
        }
    }

    private static Func<float, TMetrics> BuildMetricsDelegate<TMetrics>(MethodInfo measureTabular, Func<float, string, Vector2> measureAtPx) =>
        px => (TMetrics)measureTabular.Invoke(null, new object[] { (Func<string, Vector2>)(s => measureAtPx(px, s)) })!;

    private static async Task InvokeEffectExpressAsync(Delegate handler, Assembly sdkAsm, int effectId, int effectDid, float duration, double? appTimestamp)
    {
        var expressType = sdkAsm.GetType("VoK.Sdk.Ddo.IEffectExpress")!;
        object ev = DynamicMock.CreateCustom(expressType, (mi, _) => mi.Name switch
        {
            "get_EffectId" => (int?)effectId,
            "get_EffectDid" => effectDid,
            "get_Duration" => (float?)duration,
            "get_ApplicationTimestamp" => appTimestamp,
            "get_CreatedDateTime" => DateTime.UtcNow,
            _ => null
        });
        await (Task)handler.DynamicInvoke(ev)!;
    }

    private static async Task InvokeEffectUpdateAsync(Delegate handler, Assembly sdkAsm, int effectId, float originalDuration, int remainingSeconds, bool isPaused)
    {
        var updType = sdkAsm.GetType("VoK.Sdk.Ddo.IEffectUpdateDuration")!;
        object ev = DynamicMock.CreateCustom(updType, (mi, _) => mi.Name switch
        {
            "get_EffectId" => effectId,
            "get_OriginalDuration" => originalDuration,
            "get_RemainingSeconds" => remainingSeconds,
            "get_IsPaused" => isPaused,
            _ => null
        });
        await (Task)handler.DynamicInvoke(ev)!;
    }

    private static async Task InvokeChatAsync(MockDdoState state, Assembly sdkAsm, string rest)
    {
        var cmdType = sdkAsm.GetType("VoK.Sdk.Ddo.IChatCommand")!;
        object cmd = DynamicMock.CreateChatCommand(cmdType, "alch", rest);
        var task = (Task)state.ChatHandler!.DynamicInvoke(cmd)!;
        await task;
    }

    private static async Task InvokeKeyAsync(Delegate handler, Assembly sdkAsm, int vk, bool ctrl, bool shift, bool alt, bool win, bool isDown)
    {
        var argsType = sdkAsm.GetType("VoK.Sdk.Events.HotKeyEventArgs")!;
        var ctor = argsType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 8);
        object keyArgs = ctor.Invoke(new object[] { vk, 0u, ctrl, shift, alt, win, !isDown, isDown });
        var task = (Task)handler.DynamicInvoke(keyArgs)!;
        await task;
    }

    private static void VerifyPng36x36(byte[] bytes)
    {
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        for (int i = 0; i < sig.Length; i++)
            if (bytes[i] != sig[i]) Fail("Icon.png does not start with valid PNG signature");
        int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        Require(width == 36 && height == 36, $"Icon.png is valid PNG with exact dimensions {width}x{height}");
    }

    // Minimal WinVerifyTrust interop (called only on Windows when verifying signed DH 5 archives)
    private static uint WinVerifyTrustFile(string filePath)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = Marshal.StringToCoTaskMemUni(filePath)
        };
        IntPtr filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 0, // WTD_STATEACTION_IGNORE
                dwProvFlags = 0x00000010 // WTD_REVOCATION_CHECK_NONE
            };
            Guid action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        finally
        {
            Marshal.FreeCoTaskMem(filePtr);
            Marshal.FreeCoTaskMem(fileInfo.pcwszFilePath);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    private sealed class IsolatedPluginLoadContext : AssemblyLoadContext
    {
        private readonly string _sdkPath;
        private readonly string? _sdkDir;
        private readonly string? _dh5RuntimeDir;

        public IsolatedPluginLoadContext(string sdkPath, bool isCollectible) : base(isCollectible: isCollectible)
        {
            _sdkPath = sdkPath;
            _sdkDir = Path.GetDirectoryName(sdkPath);
            string candidate = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DungeonHelper", "current");
            _dh5RuntimeDir = Directory.Exists(candidate) ? candidate : null;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name == "VoK.Sdk") return LoadFromAssemblyPath(_sdkPath);
            if (!string.IsNullOrEmpty(assemblyName.Name))
            {
                string fileName = assemblyName.Name + ".dll";
                if (_sdkDir is not null)
                {
                    string inSdk = Path.Combine(_sdkDir, fileName);
                    if (File.Exists(inSdk)) return LoadFromAssemblyPath(inSdk);
                }
                if (_dh5RuntimeDir is not null)
                {
                    string inDh5 = Path.Combine(_dh5RuntimeDir, fileName);
                    if (File.Exists(inDh5)) return LoadFromAssemblyPath(inDh5);
                }
            }
            return null;
        }
    }

    private sealed class MockDdoState
    {
        public ulong CharacterId = 0x100001UL;
        public string ServerName = "Cormyr";
        public string EntityName = "TestAlch";
        public string CharacterName = "TestAlch";
        public bool InTown;
        public bool ActiveSpikePresent = true;
        public bool IncludeBaseStanceEffect = true;
        public int AlchemistLevel = 20;
        public bool OmitAlchemistLevelProperty;
        public bool ThrowOnUpdateProperties;
        public bool EngineOrange = true;
        public bool EnginePurple;
        public bool EngineGreen;
        public int MostRecentSpellColor = 3; // Crimsonite
        public bool VerifyWave1Concurrency;
        public bool Wave1RanConcurrently;
        public TaskCompletionSource<bool>? Wave1Barrier;
        public HashSet<uint> HydratedPropertyIds { get; } = new();
        public Delegate? ChatHandler;
        public Delegate? KeyDownHandler;
        public Delegate? KeyUpHandler;
        public Delegate? EffectExpressHandler;
        public Delegate? EffectSuppressHandler;
        public Delegate? EffectUpdateHandler;
        public Delegate? HotbarChangeHandler;
        public Delegate? HotbarUsageHandler;
        public bool ChatRemoved;
        public int GetActiveEffectsCallCount;
        public int GetHotbarMapCallCount;
        public int GetServerTimestampCallCount;
        public int GetEntityAsyncCallCount;
        public int UpdateAsyncCallCount;
        public double ServerTimestamp = 1000.0;
        public double CrimsoniteCooldownExpiry;
        public double ItemClickyCooldownExpiry;
        public double LearnedCooldownExpiry;
        public bool LearnedTimerActiveAfterUpdate;
        public bool UseMockPropertyMaster;
        public bool FailFirstGetEntityForCafe0003;
        public bool EnableV124HotbarSlots;
        public bool UseMidSessionFallbackScenario;
        public List<string> PrintedLines { get; } = new();
        public (uint Bar, uint Slot)? LastHotbarInvoke;
        public (uint Did, ulong TargetId)? LastActionInvoke;
        public int ActionInvokeCount;
    }

    private class DynamicMock : DispatchProxy
    {
        private MockDdoState _state = null!;
        private Assembly _sdkAsm = null!;
        private Func<MethodInfo, object?[]?, object?>? _custom;

        public static object Create(Type interfaceType, MockDdoState state, Assembly sdkAsm)
        {
            var m = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), Type.EmptyTypes)!.MakeGenericMethod(interfaceType, typeof(DynamicMock));
            var proxy = (DynamicMock)m.Invoke(null, null)!;
            proxy._state = state;
            proxy._sdkAsm = sdkAsm;
            return proxy;
        }

        public static object CreateCustom(Type interfaceType, Func<MethodInfo, object?[]?, object?> handler)
        {
            var m = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), Type.EmptyTypes)!.MakeGenericMethod(interfaceType, typeof(DynamicMock));
            var proxy = (DynamicMock)m.Invoke(null, null)!;
            proxy._custom = handler;
            return proxy;
        }

        public static object CreateChatCommand(Type chatCmdType, string token, string rest)
        {
            return CreateCustom(chatCmdType, (mi, _) => mi.Name switch
            {
                "get_Token" => token,
                "get_Rest" => rest,
                _ => null
            });
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            if (_custom is not null) return _custom(targetMethod, args);

            string name = targetMethod.Name;
            Type ret = targetMethod.ReturnType;

            // IDdoEventProvider registrars
            if (ret.IsInterface && ret.Name.StartsWith("IEventRegistrar", StringComparison.Ordinal))
            {
                return CreateCustom(ret, (mi, a) =>
                {
                    if (mi.Name == "AddHandler" && a is { Length: 1 } && a[0] is Delegate del)
                    {
                        if (name == "get_KeyDown") _state.KeyDownHandler = del;
                        else if (name == "get_KeyUp") _state.KeyUpHandler = del;
                        else if (name == "get_OnEffectExpress") _state.EffectExpressHandler = del;
                        else if (name == "get_OnEffectSuppress") _state.EffectSuppressHandler = del;
                        else if (name == "get_OnEffectUpdateDuration") _state.EffectUpdateHandler = del;
                        else if (name == "get_OnHotbarChange") _state.HotbarChangeHandler = del;
                        else if (name == "get_OnHotbarUsage") _state.HotbarUsageHandler = del;
                    }
                    return null;
                });
            }
            if (ret.IsInterface && ret.Name.StartsWith("IKeyedEventRegistrar", StringComparison.Ordinal))
            {
                return CreateCustom(ret, (mi, a) =>
                {
                    if (mi.Name == "AddHandler" && a is { Length: 2 } && (string?)a[0] == "alch")
                    {
                        _state.ChatHandler = a[1] as Delegate;
                        return true;
                    }
                    if (mi.Name == "RemoveHandler" && a is { Length: 1 } && (string?)a[0] == "alch")
                    {
                        _state.ChatRemoved = true;
                        return null;
                    }
                    return mi.ReturnType == typeof(bool) ? true : null;
                });
            }

            switch (name)
            {
                case "GetCurrentCharacterId":
                    return (ulong?)_state.CharacterId;
                case "GetServerName":
                    return _state.ServerName;
                case "GetCurrentCharacterNameAsync":
                    return Task.FromResult(_state.CharacterName);
                case "InTownAsync":
                {
                    if (_state.VerifyWave1Concurrency)
                    {
                        _state.VerifyWave1Concurrency = false;
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _state.Wave1Barrier = tcs;
                        return WaitInTownAsync(tcs, _state);
                    }
                    return Task.FromResult<bool?>(_state.InTown);
                }
                case "GetCurrentCharacterAsync":
                {
                    if (_state.Wave1Barrier is { } barrier)
                    {
                        _state.Wave1RanConcurrently = true;
                        barrier.TrySetResult(true);
                    }
                    var entityType = _sdkAsm.GetType("VoK.Sdk.IEntity")!;
                    var i32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IInt32Property")!;
                    var bytePropType = _sdkAsm.GetType("VoK.Sdk.Properties.IByteProperty")!;
                    object? GetMockProp(uint pid) => pid switch
                    {
                        0x1000BBE1u when !_state.OmitAlchemistLevelProperty => CreateCustom(i32PropType, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_Int32Value" => (int?)_state.AlchemistLevel,
                            "get_Value" => (object)_state.AlchemistLevel,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000BD9Bu => CreateCustom(bytePropType, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_ByteValue" => (byte)(_state.EngineOrange ? 1 : 0),
                            "get_Value" => (object)_state.EngineOrange,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000BD9Au => CreateCustom(bytePropType, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_ByteValue" => (byte)(_state.EnginePurple ? 1 : 0),
                            "get_Value" => (object)_state.EnginePurple,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000BD99u => CreateCustom(bytePropType, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_ByteValue" => (byte)(_state.EngineGreen ? 1 : 0),
                            "get_Value" => (object)_state.EngineGreen,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000BEE5u => CreateCustom(i32PropType, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_Int32Value" => (int?)_state.MostRecentSpellColor,
                            "get_Value" => (object)_state.MostRecentSpellColor,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000F101u when _state.CrimsoniteCooldownExpiry > 0.0 => CreateCustom(_sdkAsm.GetType("VoK.Sdk.Properties.IDoubleProperty")!, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_DoubleValue" => (double?)_state.CrimsoniteCooldownExpiry,
                            "get_Value" => (object)_state.CrimsoniteCooldownExpiry,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000F201u when _state.ItemClickyCooldownExpiry > 0.0 => CreateCustom(_sdkAsm.GetType("VoK.Sdk.Properties.IDoubleProperty")!, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_DoubleValue" => (double?)_state.ItemClickyCooldownExpiry,
                            "get_Value" => (object)_state.ItemClickyCooldownExpiry,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000F301u when !_state.UseMockPropertyMaster && _state.LearnedTimerActiveAfterUpdate && _state.LearnedCooldownExpiry > 0.0 => CreateCustom(_sdkAsm.GetType("VoK.Sdk.Properties.IDoubleProperty")!, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_PropertyName" => "CustomCooldownTimer",
                            "get_DoubleValue" => (double?)_state.LearnedCooldownExpiry,
                            "get_Value" => (object)_state.LearnedCooldownExpiry,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        0x1000F302u when _state.UseMockPropertyMaster && _state.LearnedTimerActiveAfterUpdate && _state.LearnedCooldownExpiry > 0.0 => CreateCustom(_sdkAsm.GetType("VoK.Sdk.Properties.IDoubleProperty")!, (m, _) => m.Name switch
                        {
                            "get_PropertyId" => pid,
                            "get_PropertyName" => "Timer_Spell_Custom",
                            "get_DoubleValue" => (double?)_state.LearnedCooldownExpiry,
                            "get_Value" => (object)_state.LearnedCooldownExpiry,
                            _ => DefaultFor(m.ReturnType)
                        }),
                        _ => null
                    };
                    object BuildSelfCombinedProps()
                    {
                        var propColType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyCollection")!;
                        var propType = _sdkAsm.GetType("VoK.Sdk.Properties.IProperty")!;
                        var dblPropType = _sdkAsm.GetType("VoK.Sdk.Properties.IDoubleProperty")!;
                        var pListType = typeof(List<>).MakeGenericType(propType);
                        var pList = Activator.CreateInstance(pListType)!;
                        if (_state.LearnedTimerActiveAfterUpdate && _state.LearnedCooldownExpiry > 0.0)
                        {
                            if (!_state.UseMockPropertyMaster)
                            {
                                object learnedCd = CreateCustom(dblPropType, (m, _) => m.Name switch
                                {
                                    "get_PropertyId" => 0x1000F301u,
                                    "get_PropertyName" => "CustomCooldownTimer",
                                    "get_DoubleValue" => (double?)_state.LearnedCooldownExpiry,
                                    "get_Value" => (object)_state.LearnedCooldownExpiry,
                                    _ => DefaultFor(m.ReturnType)
                                });
                                pListType.GetMethod("Add")!.Invoke(pList, new[] { learnedCd });
                            }
                            else
                            {
                                object pmType13Cd = CreateCustom(dblPropType, (m, _) => m.Name switch
                                {
                                    "get_PropertyId" => 0x1000F302u,
                                    "get_PropertyName" => "Timer_Spell_Custom",
                                    "get_DoubleValue" => (double?)_state.LearnedCooldownExpiry,
                                    "get_Value" => (object)_state.LearnedCooldownExpiry,
                                    _ => DefaultFor(m.ReturnType)
                                });
                                pListType.GetMethod("Add")!.Invoke(pList, new[] { pmType13Cd });
                            }
                            object nonCdLowId = CreateCustom(dblPropType, (m, _) => m.Name switch
                            {
                                "get_PropertyId" => 0x00001234u,
                                "get_PropertyName" => "Position_X",
                                "get_DoubleValue" => (double?)(_state.ServerTimestamp + 99.0),
                                "get_Value" => (object)(_state.ServerTimestamp + 99.0),
                                _ => DefaultFor(m.ReturnType)
                            });
                            object nonCdHighIdStat = CreateCustom(dblPropType, (m, _) => m.Name switch
                            {
                                "get_PropertyId" => 0x10005678u,
                                "get_PropertyName" => "Character_Stat_SpellPower",
                                "get_DoubleValue" => (double?)(_state.ServerTimestamp + 50.0),
                                "get_Value" => (object)(_state.ServerTimestamp + 50.0),
                                _ => DefaultFor(m.ReturnType)
                            });
                            object expiredCd = CreateCustom(dblPropType, (m, _) => m.Name switch
                            {
                                "get_PropertyId" => 0x1000F398u,
                                "get_PropertyName" => "ExpiredCooldownTimer",
                                "get_DoubleValue" => (double?)(_state.ServerTimestamp + 0.02),
                                "get_Value" => (object)(_state.ServerTimestamp + 0.02),
                                _ => DefaultFor(m.ReturnType)
                            });
                            object multiDayLockout = CreateCustom(dblPropType, (m, _) => m.Name switch
                            {
                                "get_PropertyId" => 0x1000F399u,
                                "get_PropertyName" => "MultiDayCooldownTimer",
                                "get_DoubleValue" => (double?)(_state.ServerTimestamp + 7200.0),
                                "get_Value" => (object)(_state.ServerTimestamp + 7200.0),
                                _ => DefaultFor(m.ReturnType)
                            });
                            pListType.GetMethod("Add")!.Invoke(pList, new[] { nonCdLowId });
                            pListType.GetMethod("Add")!.Invoke(pList, new[] { nonCdHighIdStat });
                            pListType.GetMethod("Add")!.Invoke(pList, new[] { expiredCd });
                            pListType.GetMethod("Add")!.Invoke(pList, new[] { multiDayLockout });
                        }
                        return CreateCustom(propColType, (m, a) => m.Name switch
                        {
                            "get_Properties" => pList,
                            "GetProperty" => a is { Length: 1 } ? GetMockProp((uint)a[0]!) : null,
                            _ => DefaultFor(m.ReturnType)
                        });
                    }
                    object entity = CreateCustom(entityType, (mi, a) => mi.Name switch
                    {
                        "get_SpellPoints_Current" => (int?)1200,
                        "get_SpellPoints_Max" => (int?)2000,
                        "get_Name" => _state.EntityName,
                        "get_IsDeleted" => false,
                        "UpdateProperties" => RecordHydration(a, _state),
                        "UpdateAsync" => RecordEntityUpdateAsync(_state),
                        "GetCombinedPropertyCollection" => BuildSelfCombinedProps(),
                        "GetProperty" => a is { Length: 1 } ? GetMockProp((uint)a[0]!) : null,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(entityType).Invoke(null, new[] { entity });
                }
                case "GetEntityAsync":
                {
                    _state.GetEntityAsyncCallCount++;
                    ulong iid = args is { Length: 1 } ? (ulong)args[0]! : 0UL;
                    var entityType = _sdkAsm.GetType("VoK.Sdk.IEntity")!;
                    var propColType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyCollection")!;
                    var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                    object? itemEnt = null;
                    if (iid == 0xCAFE0001UL)
                    {
                        // Item with Usage_Usable_m_didAction (0x10001AE9) -> 0x70055002u
                        object wProps = CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001AE9u ? (uint?)0x70055002u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        itemEnt = CreateCustom(entityType, (mi, _) => mi.Name switch
                        {
                            "get_InstanceId" => iid,
                            "get_WeenieId" => (uint?)0x70055001u,
                            "get_WeeniePropertyCollection" => wProps,
                            "get_IsDeleted" => false,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    else if (iid == 0xCAFE0002UL)
                    {
                        // Item whose WeeniePropertyCollection carries 0x10001DCA directly while GetWeenieProperties(0x70055010) is unmocked/empty
                        object directT1 = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DCAu,
                            "get_UInt32Value" => (uint?)0x1000F202u,
                            "get_Value" => (object)0x1000F202u,
                            "get_RawUInt32" => 0x1000F202u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        object wProps = CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "GetProperty" => a is { Length: 1 } && (uint)a[0]! == 0x10001DCAu ? directT1 : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        itemEnt = CreateCustom(entityType, (mi, _) => mi.Name switch
                        {
                            "get_InstanceId" => iid,
                            "get_WeenieId" => (uint?)0x70055010u,
                            "get_WeeniePropertyCollection" => wProps,
                            "get_IsDeleted" => false,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    else if (iid == 0xCAFE0003UL)
                    {
                        if (_state.FailFirstGetEntityForCafe0003)
                        {
                            _state.FailFirstGetEntityForCafe0003 = false;
                            itemEnt = null;
                        }
                        else
                        {
                            object wProps = CreateCustom(propColType, (mi, a) => mi.Name switch
                            {
                                "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001AE9u ? (uint?)0x70055002u : null,
                                _ => DefaultFor(mi.ReturnType)
                            });
                            itemEnt = CreateCustom(entityType, (mi, _) => mi.Name switch
                            {
                                "get_InstanceId" => iid,
                                "get_WeenieId" => (uint?)0x70055003u,
                                "get_WeeniePropertyCollection" => wProps,
                                "get_IsDeleted" => false,
                                _ => DefaultFor(mi.ReturnType)
                            });
                        }
                    }
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(entityType).Invoke(null, new[] { itemEnt });
                }
                case "get_PropertyMaster":
                {
                    if (!_state.UseMockPropertyMaster) return null;
                    var pmType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyMaster")!;
                    var pdType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyDefinition")!;
                    return CreateCustom(pmType, (mi, a) => mi.Name switch
                    {
                        "GetPropertyDefinition" when a is { Length: 1 } => (uint)a[0]! switch
                        {
                            0x1000F302u or 0x1000F398u or 0x1000F399u => CreateCustom(pdType, (dm, _) => dm.Name switch
                            {
                                "get_PropertyId" => (uint)a[0]!,
                                "get_Name" => "Timer_Spell_Custom",
                                "get_PropertyType" => 13u,
                                _ => DefaultFor(dm.ReturnType)
                            }),
                            0x10005678u => CreateCustom(pdType, (dm, _) => dm.Name switch
                            {
                                "get_PropertyId" => 0x10005678u,
                                "get_Name" => "Character_Stat_SpellPower",
                                "get_PropertyType" => 5u,
                                _ => DefaultFor(dm.ReturnType)
                            }),
                            _ => null
                        },
                        _ => DefaultFor(mi.ReturnType)
                    });
                }
                case "GetServerTimestamp":
                    _state.GetServerTimestampCallCount++;
                    return _state.ServerTimestamp;
                case "get_Enhancements":
                {
                    var treeType = _sdkAsm.GetType("VoK.Sdk.Ddo.IEnhancementTree")!;
                    var listType = typeof(List<>).MakeGenericType(treeType);
                    var list = Activator.CreateInstance(listType)!;
                    if (_state.UseMidSessionFallbackScenario)
                    {
                        object tree = CreateCustom(treeType, (mi, _) => mi.Name switch
                        {
                            "get_Name" => "Bombardier",
                            "get_SelectedEnhancements" => (IReadOnlyCollection<uint>)new uint[] { 0x70040199u, 0x70040100u },
                            _ => DefaultFor(mi.ReturnType)
                        });
                        listType.GetMethod("Add")!.Invoke(list, new[] { tree });
                    }
                    return list;
                }
                case "get_DestinyTrees":
                {
                    var treeType = _sdkAsm.GetType("VoK.Sdk.Ddo.IEnhancementTree")!;
                    return Activator.CreateInstance(typeof(List<>).MakeGenericType(treeType))!;
                }
                case "GetCharacterBuildDataAsync":
                {
                    var charType = _sdkAsm.GetType("VoK.Sdk.Ddo.ICharacter")!;
                    object? ch = null;
                    if (_state.UseMidSessionFallbackScenario)
                    {
                        var propColType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyCollection")!;
                        var arrPropType = _sdkAsm.GetType("VoK.Sdk.Properties.IArrayProperty")!;
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        var propType = _sdkAsm.GetType("VoK.Sdk.Properties.IProperty")!;
                        var innerListType = typeof(List<>).MakeGenericType(propType);
                        var innerList = Activator.CreateInstance(innerListType)!;
                        object spellEntry = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100012E8u,
                            "get_UInt32Value" => (uint?)0x70040200u,
                            "get_Value" => (object)0x70040200u,
                            "get_RawUInt32" => 0x70040200u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        innerListType.GetMethod("Add")!.Invoke(innerList, new[] { spellEntry });
                        object spellArray = CreateCustom(arrPropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001529u,
                            "get_Properties" => innerList,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        var rootList = Activator.CreateInstance(innerListType)!;
                        innerListType.GetMethod("Add")!.Invoke(rootList, new[] { spellArray });
                        object buildProps = CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => rootList,
                            "GetArrayProperty" => a is { Length: 1 } && (uint)a[0]! == 0x10001529u ? spellArray : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        ch = CreateCustom(charType, (mi, _) => mi.Name switch
                        {
                            "get_Id" => _state.CharacterId,
                            "get_Name" => _state.CharacterName,
                            "get_Properties" => buildProps,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(charType).Invoke(null, new[] { ch });
                }
                case "GetActiveEffects":
                {
                    _state.GetActiveEffectsCallCount++;
                    var effectType = _sdkAsm.GetType("VoK.Sdk.Ddo.IActiveEffect")!;
                    var dictType = typeof(Dictionary<,>).MakeGenericType(typeof(int), effectType);
                    var dict = Activator.CreateInstance(dictType)!;
                    var add = dictType.GetMethod("Add")!;

                    if (_state.IncludeBaseStanceEffect)
                    {
                        // Persistent Pyrite Reaction base stance (DID 2001, duration -1)
                        object baseStance = CreateCustom(effectType, (mi, _) => mi.Name switch
                        {
                            "get_EffectId" => 50,
                            "get_EffectDid" => 2001,
                            "get_Duration" => (float?)-1f,
                            "get_Expiration" => (DateTime?)DateTime.MaxValue,
                            "get_Created" => DateTime.UtcNow.AddMinutes(-5),
                            "get_IsPaused" => false,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        add.Invoke(dict, new[] { (object)50, baseStance });
                    }

                    if (_state.ActiveSpikePresent)
                    {
                        object spike = CreateCustom(effectType, (mi, _) => mi.Name switch
                        {
                            "get_EffectId" => 51,
                            "get_EffectDid" => 2002,
                            "get_Duration" => (float?)12f,
                            "get_Expiration" => (DateTime?)DateTime.UtcNow.AddSeconds(8.5),
                            "get_Created" => DateTime.UtcNow.AddSeconds(-3.5),
                            "get_IsPaused" => false,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        add.Invoke(dict, new[] { (object)51, spike });
                    }
                    return dict;
                }
                case "GetHotbarMap":
                {
                    _state.GetHotbarMapCallCount++;
                    var slotType = _sdkAsm.GetType("VoK.Sdk.Ddo.IHotbarSlot")!;
                    if (_state.UseMidSessionFallbackScenario)
                    {
                        var midArr = Array.CreateInstance(slotType, 2);
                        // Non-Alchemist ItemIid != 0 consumable ("Goldskin Potion", 0 Modifier2Flags): must NOT hijack Ceruleite when no ItemIid==0 Ceruleite is on hotbar!
                        object nonAlchPotion = CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 0u,
                            "get_Slot" => 0u,
                            "get_ItemIid" => 0x5555UL,
                            "get_ReferenceDid" => 3099u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        // ItemIid != 0 Alchemist vial shortcut linking via 0x100011AF (Spell) to AlchemistRed
                        object vialSlot = CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 1u,
                            "get_Slot" => 0u,
                            "get_ItemIid" => 0x9999UL,
                            "get_ReferenceDid" => 0x70040001u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        midArr.SetValue(nonAlchPotion, 0);
                        midArr.SetValue(vialSlot, 1);
                        return midArr;
                    }
                    var arr = Array.CreateInstance(slotType, _state.EnableV124HotbarSlots ? 9 : 4);
                    // Earlier Bar 0, Slot 0 consumable item (ItemIid != 0): must be excluded even though name matches Ceruleite
                    object slotPotion = CreateCustom(slotType, (mi, _) => mi.Name switch
                    {
                        "get_Bar" => 0u,
                        "get_Slot" => 0u,
                        "get_ItemIid" => 0x5555UL,
                        "get_ReferenceDid" => 3099u,
                        "get_ShortcutType" => 2u,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    // Earlier Bar 0, Slot 1 weapon set (ShortcutType == 18): must be excluded
                    object slotWeaponSet = CreateCustom(slotType, (mi, _) => mi.Name switch
                    {
                        "get_Bar" => 0u,
                        "get_Slot" => 1u,
                        "get_ItemIid" => 0UL,
                        "get_ReferenceDid" => 3001u,
                        "get_ShortcutType" => 18u,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    // Bar 2, Slot 3 -> outer SLA/selector 0x70032B30 pointing via Usage_Usable_m_didAction (0x10001AE9) to 3001
                    object slotBlue = CreateCustom(slotType, (mi, _) => mi.Name switch
                    {
                        "get_Bar" => 2u,
                        "get_Slot" => 3u,
                        "get_ItemIid" => 0UL,
                        "get_ReferenceDid" => 0x70032B30u,
                        "get_ShortcutType" => 1u,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    object slotYellow = CreateCustom(slotType, (mi, _) => mi.Name switch
                    {
                        "get_Bar" => 2u,
                        "get_Slot" => 4u,
                        "get_ItemIid" => 0UL,
                        "get_ReferenceDid" => 3002u,
                        "get_ShortcutType" => 1u,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    arr.SetValue(slotPotion, 0);
                    arr.SetValue(slotWeaponSet, 1);
                    arr.SetValue(slotBlue, 2);
                    arr.SetValue(slotYellow, 3);
                    if (_state.EnableV124HotbarSlots)
                    {
                        // Bar 3 (1-based Bar 4), Slot 0 (Slot 1): ItemIid=0xCAFE0001, ReferenceDid=0
                        arr.SetValue(CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 3u,
                            "get_Slot" => 0u,
                            "get_ItemIid" => 0xCAFE0001UL,
                            "get_ReferenceDid" => 0u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        }), 4);
                        // Bar 3 (1-based Bar 4), Slot 1 (Slot 2): ItemIid=0xCAFE0002, ReferenceDid=0
                        arr.SetValue(CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 3u,
                            "get_Slot" => 1u,
                            "get_ItemIid" => 0xCAFE0002UL,
                            "get_ReferenceDid" => 0u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        }), 5);
                        // Bar 5 (1-based Bar 6), Slot 0 (Slot 1): unmapped static timer action 0x70066001
                        arr.SetValue(CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 5u,
                            "get_Slot" => 0u,
                            "get_ItemIid" => 0UL,
                            "get_ReferenceDid" => 0x70066001u,
                            "get_ShortcutType" => 1u,
                            _ => DefaultFor(mi.ReturnType)
                        }), 6);
                        // Bar 3 (1-based Bar 4), Slot 2 (Slot 3): ItemIid=0xCAFE0003 (transient null on tick 1 -> resolves on tick 2)
                        arr.SetValue(CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 3u,
                            "get_Slot" => 2u,
                            "get_ItemIid" => 0xCAFE0003UL,
                            "get_ReferenceDid" => 0u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        }), 7);
                        // Bar 3 (1-based Bar 4), Slot 3 (Slot 4): ItemIid=0xCAFE0099 (ghost/missing item, always null)
                        arr.SetValue(CreateCustom(slotType, (mi, _) => mi.Name switch
                        {
                            "get_Bar" => 3u,
                            "get_Slot" => 3u,
                            "get_ItemIid" => 0xCAFE0099UL,
                            "get_ReferenceDid" => 0u,
                            "get_ShortcutType" => 2u,
                            _ => DefaultFor(mi.ReturnType)
                        }), 8);
                    }
                    return arr;
                }
                case "GetSpellbooks":
                {
                    var sbType = _sdkAsm.GetType("VoK.Sdk.Ddo.ISpellbook")!;
                    var listType = typeof(List<>).MakeGenericType(sbType);
                    var list = Activator.CreateInstance(listType)!;
                    if (_state.UseMidSessionFallbackScenario)
                        return list; // empty spellbook when DH attached mid-session
                    // Real DDO class-selector DID (0x70032B37) has NO Name/Modifier2 directly; links via Spell_Master (0x100011CB) to 0x70032B52
                    object sb = CreateCustom(sbType, (mi, _) => mi.Name switch
                    {
                        "get_PreparedSpells" => (IReadOnlyCollection<uint>)new uint[] { 0x70032B37u },
                        "get_KnownSpells" => (IReadOnlyCollection<uint>)Array.Empty<uint>(),
                        _ => DefaultFor(mi.ReturnType)
                    });
                    listType.GetMethod("Add")!.Invoke(list, new[] { sb });
                    return list;
                }
                case "GetWeenieProperties":
                {
                    uint did = args is { Length: 1 } ? (uint)args[0]! : 0u;
                    var propColType = _sdkAsm.GetType("VoK.Sdk.Properties.IPropertyCollection")!;
                    var sipType = _sdkAsm.GetType("VoK.Sdk.Properties.IStringInfoProperty")!;
                    var bfType = _sdkAsm.GetType("VoK.Sdk.Properties.IBitFieldProperty")!;
                    var propType = _sdkAsm.GetType("VoK.Sdk.Properties.IProperty")!;
                    var listType = typeof(List<>).MakeGenericType(propType);
                    var list = Activator.CreateInstance(listType)!;

                    // Outer selector weenies carry ZERO Name and ZERO Modifier2 — only Spell_Master / Usage_Usable_m_didAction link
                    if (did == 0x70032B37u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x100011CBu ? (uint?)0x70032B52u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70032B30u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001AE9u ? (uint?)3001u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Mid-session ItemIid!=0 vial shortcut: 0x70040001 --(0x100011AF Spell)--> 0x70040002 (0x0000011C Name + AlchemistRed)
                    if (did == 0x70040001u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x100011AFu ? (uint?)0x70040002u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Passive enhancement (Feat_Active = false): must be skipped
                    if (did == 0x70040199u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetBytePropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001808u ? (byte?)0 : null,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10005CFDu ? (uint?)0x70040104u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Active Enhancement SLA 5-hop chain: 0x70040100 --(0x10005CFD)--> 0x70040101 (Feat_Active=1, outer SLA!)
                    // --(0x10001809 Feat_BaseFeat)--> 0x70040102 --(0x1000354D GrantedSpell)--> 0x70040103 --(0x100011CB Spell_Master)--> 0x70040104 (AlchemistYellow)
                    if (did == 0x70040100u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10005CFDu ? (uint?)0x70040101u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70040101u)
                    {
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        object slaTimer1 = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DCAu,
                            "get_UInt32Value" => (uint?)0x1000BEE9u,
                            "get_Value" => (object)0x1000BEE9u,
                            "get_RawUInt32" => 0x1000BEE9u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        object qualName = CreateCustom(sipType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100018AAu,
                            "get_IsLiteral" => true,
                            "get_Text" => "Gildleaf SLA",
                            "GetText" => "Gildleaf SLA",
                            _ => DefaultFor(mi.ReturnType)
                        });
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetProperty" => a is { Length: 1 } && (uint)a[0]! == 0x10001DCAu ? slaTimer1 : null,
                            "GetBytePropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001808u ? (byte?)1 : null,
                            "GetStringInfoProperty" => a is { Length: 1 } && (uint)a[0]! == 0x100018AAu ? qualName : null,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001809u ? (uint?)0x70040102u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70040102u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x1000354Du ? (uint?)0x70040103u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70040103u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x100011CBu ? (uint?)0x70040104u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Active SLA Feat 0x70040150 carrying its own 0x10001DCA (0x1000BEE9) AND Spell_Selector (0x10002CB1 -> 0x70032B82)
                    if (did == 0x70040150u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetBytePropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001808u ? (byte?)1 : null,
                            "GetUInt32PropertyValue" => a is { Length: 1 } ? (uint)a[0]! switch
                            {
                                0x10001DCAu => (uint?)0x1000BEE9u,
                                0x10002CB1u => (uint?)0x70032B82u,
                                _ => null
                            } : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Multi-selector mock spells: 0x70032F68 --(0x10002CB1 Spell_Selector)--> 0x70032B82 --(0x100011CB Spell_Master)--> 0x70032B83
                    if (did == 0x70032F68u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10002CB1u ? (uint?)0x70032B82u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70032B82u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x100011CBu ? (uint?)0x70032B83u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70032B83u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } ? (uint)a[0]! switch
                            {
                                0x10001DCAu => (uint?)0x1000BEE1u,
                                0x10001DC6u => (uint?)0x10001DCEu,
                                0x10001DC7u => (uint?)0x10001DCFu,
                                _ => null
                            } : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Multi-selector Spell_Choice_Array (0x10002CB2): 0x70005E2B -> [0x70005E2C] -> Spell_Master 0x70005E2D
                    if (did == 0x70005E2Bu)
                    {
                        var arrPropType = _sdkAsm.GetType("VoK.Sdk.Properties.IArrayProperty")!;
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        var choiceList = Activator.CreateInstance(listType)!;
                        object choiceItem = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100011AFu,
                            "get_UInt32Value" => (uint?)0x70005E2Cu,
                            "get_Value" => (object)0x70005E2Cu,
                            "get_RawUInt32" => 0x70005E2Cu,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        listType.GetMethod("Add")!.Invoke(choiceList, new[] { choiceItem });
                        object choiceArr = CreateCustom(arrPropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10002CB2u,
                            "get_Properties" => choiceList,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetArrayProperty" => a is { Length: 1 } && (uint)a[0]! == 0x10002CB2u ? choiceArr : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70005E2Eu)
                    {
                        // Spell_Array (0x100011AD) -> sub-spell 0x70005E2B -> Spell_Choice_Array (0x10002CB2)
                        var arrPropType = _sdkAsm.GetType("VoK.Sdk.Properties.IArrayProperty")!;
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        var subList = Activator.CreateInstance(listType)!;
                        object subItem = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100011AFu,
                            "get_UInt32Value" => (uint?)0x70005E2Bu,
                            "get_Value" => (object)0x70005E2Bu,
                            "get_RawUInt32" => 0x70005E2Bu,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        listType.GetMethod("Add")!.Invoke(subList, new[] { subItem });
                        object spellArr = CreateCustom(arrPropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100011ADu,
                            "get_Properties" => subList,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetArrayProperty" => a is { Length: 1 } && (uint)a[0]! == 0x100011ADu ? spellArr : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70005E2Cu)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x100011CBu ? (uint?)0x70005E2Du : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70005E2Du)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } ? (uint)a[0]! switch
                            {
                                0x10001DCAu => (uint?)0x1000AAA1u,
                                0x10001DC6u => (uint?)0x1000AAA2u,
                                0x10001DC7u => (uint?)0x1000AAA3u,
                                _ => null
                            } : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    // Item clicky usable action 0x70055002 -> Timer1 0x1000F201
                    if (did == 0x70055002u)
                    {
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetUInt32PropertyValue" => a is { Length: 1 } && (uint)a[0]! == 0x10001DCAu ? (uint?)0x1000F201u : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    if (did == 0x70055010u || did == 0x70066001u)
                    {
                        return null;
                    }

                    // Build-data spell with 0x100011AD (Spell_Array) child 0x70040201 (AlchemistBlue)
                    if (did == 0x70040200u)
                    {
                        var arrPropType = _sdkAsm.GetType("VoK.Sdk.Properties.IArrayProperty")!;
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        var childList = Activator.CreateInstance(listType)!;
                        object childDidProp = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100011AFu,
                            "get_UInt32Value" => (uint?)0x70040201u,
                            "get_Value" => (object)0x70040201u,
                            "get_RawUInt32" => 0x70040201u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        listType.GetMethod("Add")!.Invoke(childList, new[] { childDidProp });
                        object spellArr = CreateCustom(arrPropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x100011ADu,
                            "get_Properties" => childList,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        return CreateCustom(propColType, (mi, a) => mi.Name switch
                        {
                            "get_Properties" => list,
                            "GetArrayProperty" => a is { Length: 1 } && (uint)a[0]! == 0x100011ADu ? spellArr : null,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }

                    string label = did switch
                    {
                        2001u => "Pyrite Reaction",
                        2002u => "Pyrite Reaction Spike",
                        3001u => "Stiffen Skin",
                        3002u => "Curative Admixture: Cure Light Wounds",
                        3099u => "Goldskin Potion",
                        0x70032B52u => "Vial of Venom",
                        0x70040002u => "Multivial of Acid",
                        0x70040104u => "Gildleaf Burst",
                        0x70040201u => "Ceruleite Bottle",
                        _ => ""
                    };
                    uint mod2Flag = did switch
                    {
                        3001u or 0x70040201u => 0x12u, // AlchemistBlue
                        0x70032B52u or 0x70040002u => 0x11u, // AlchemistRed
                        0x70040104u => 0x13u, // AlchemistYellow
                        _ => 0u
                    };
                    bool useActionNameProp = did is 3001u or 0x70032B52u;
                    bool useRawNameProp = did is 0x70040002u or 0x70040201u;
                    object sip = CreateCustom(sipType, (mi, _) => mi.Name switch
                    {
                        "get_PropertyId" => useActionNameProp ? 0x10001A56u : (useRawNameProp ? 0x0000011Cu : 0u),
                        "get_PropertyName" => useActionNameProp ? "Action_Action_m_siName" : "Name",
                        "get_IsLiteral" => true,
                        "get_Text" => label,
                        "GetText" => label,
                        _ => DefaultFor(mi.ReturnType)
                    });
                    listType.GetMethod("Add")!.Invoke(list, new[] { sip });
                    object? bf = mod2Flag != 0u
                        ? CreateCustom(bfType, (mi, a) => mi.Name switch
                        {
                            "get_PropertyId" => 0x1000A810u,
                            "get_PropertyName" => "Action_Action_m_eSpellModifier2Flags",
                            "get_EnumType" => "Spell_Modifier2Flags",
                            "HasEnumFlag" => a is { Length: 1 } && (uint)a[0]! == mod2Flag,
                            _ => DefaultFor(mi.ReturnType)
                        })
                        : null;
                    if (bf is not null) listType.GetMethod("Add")!.Invoke(list, new[] { bf });

                    // 0x70032B52 & 0x70040104 expose CooldownTimers via IUInt32Property ONLY (GetUInt32PropertyValue returns null!)
                    object? timer1Prop = null;
                    object? timer2Prop = null;
                    object? timer3Prop = null;
                    if (did == 0x70032B52u)
                    {
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        timer1Prop = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DCAu,
                            "get_UInt32Value" => (uint?)0x1000F101u,
                            "get_Value" => (object)0x1000F101u,
                            "get_RawUInt32" => 0x1000F101u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    else if (did == 0x70040104u)
                    {
                        var u32PropType = _sdkAsm.GetType("VoK.Sdk.Properties.IUInt32Property")!;
                        timer1Prop = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DCAu,
                            "get_UInt32Value" => (uint?)0x1000BE89u,
                            "get_Value" => (object)0x1000BE89u,
                            "get_RawUInt32" => 0x1000BE89u,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        timer2Prop = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DC6u,
                            "get_UInt32Value" => (uint?)0x10001DCEu,
                            "get_Value" => (object)0x10001DCEu,
                            "get_RawUInt32" => 0x10001DCEu,
                            _ => DefaultFor(mi.ReturnType)
                        });
                        timer3Prop = CreateCustom(u32PropType, (mi, _) => mi.Name switch
                        {
                            "get_PropertyId" => 0x10001DC7u,
                            "get_UInt32Value" => (uint?)0x10001DCFu,
                            "get_Value" => (object)0x10001DCFu,
                            "get_RawUInt32" => 0x10001DCFu,
                            _ => DefaultFor(mi.ReturnType)
                        });
                    }
                    return CreateCustom(propColType, (mi, a) => mi.Name switch
                    {
                        "get_Properties" => list,
                        "GetProperty" => a is { Length: 1 } ? (uint)a[0]! switch
                        {
                            0x10001DCAu => timer1Prop,
                            0x10001DC6u => timer2Prop,
                            0x10001DC7u => timer3Prop,
                            _ => null
                        } : null,
                        "GetBitFieldProperty" => a is { Length: 1 } && (uint)a[0]! == 0x1000A810u ? bf : null,
                        "GetStringInfoProperty" => a is { Length: 1 } && ((uint)a[0]! == 0x10001A56u && useActionNameProp || (uint)a[0]! == 0x0000011Cu && useRawNameProp) ? sip : null,
                        _ => DefaultFor(mi.ReturnType)
                    });
                }
                case "Print":
                {
                    if (args is { Length: >= 1 } && args[0] is string line)
                        _state.PrintedLines.Add(line);
                    return true;
                }
                case "InvokeHotbar":
                {
                    if (args is { Length: >= 2 })
                        _state.LastHotbarInvoke = ((uint)args[0]!, (uint)args[1]!);
                    return true;
                }
                case "InvokeAction":
                {
                    if (args is { Length: >= 2 })
                    {
                        _state.LastActionInvoke = ((uint)args[0]!, (ulong)args[1]!);
                        _state.ActionInvokeCount++;
                    }
                    return null;
                }
                default:
                    return DefaultFor(ret);
            }
        }

        private static async Task<bool?> WaitInTownAsync(TaskCompletionSource<bool> barrier, MockDdoState state)
        {
            var completed = await Task.WhenAny(barrier.Task, Task.Delay(1500)).ConfigureAwait(false);
            if (completed != barrier.Task)
                state.Wave1RanConcurrently = false;
            return state.InTown;
        }

        private static Task RecordEntityUpdateAsync(MockDdoState state)
        {
            state.UpdateAsyncCallCount++;
            state.LearnedTimerActiveAfterUpdate = true;
            return Task.CompletedTask;
        }

        private static Task RecordHydration(object?[]? args, MockDdoState state)
        {
            if (state.ThrowOnUpdateProperties)
                return Task.FromException(new InvalidOperationException("Simulated hydration failure"));
            if (args is { Length: 1 } && args[0] is IEnumerable<uint> ids)
            {
                foreach (uint id in ids) state.HydratedPropertyIds.Add(id);
            }
            return Task.CompletedTask;
        }

        private static object? DefaultFor(Type t)
        {
            if (t == typeof(void)) return null;
            if (t == typeof(Task)) return Task.CompletedTask;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var arg = t.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(arg).Invoke(null, new[] { DefaultFor(arg) });
            }
            return t.IsValueType ? Activator.CreateInstance(t) : null;
        }
    }
}
