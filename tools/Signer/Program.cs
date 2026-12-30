using System.Security.Cryptography;
using OmniControl.Core.Services;

// The key that signs updates. It lies outside the repository, locked to this Windows account, and is never printed.
//   Signer key                    makes the key once and prints its public half
//   Signer sign <file> <version>  writes <file>.sig
//   Signer check <file> <version> tells whether the program would accept the file
string place = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".omnicontrol", "update-signing.key");

ECDsa Open()
{
    var key = ECDsa.Create();
    key.ImportPkcs8PrivateKey(ProtectedData.Unprotect(File.ReadAllBytes(place), null, DataProtectionScope.CurrentUser), out _);
    return key;
}

switch (args)
{
    case ["key"]:
        if (!File.Exists(place))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllBytes(place, ProtectedData.Protect(fresh.ExportPkcs8PrivateKey(), null, DataProtectionScope.CurrentUser));
        }
        using (var key = Open()) Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        return 0;
    case ["sign", var file, var version]:
        using (var key = Open()) File.WriteAllText(file + ".sig", Convert.ToBase64String(key.SignData(Updater.Statement(file, Version.Parse(version)), HashAlgorithmName.SHA256)));
        return 0;
    case ["check", var file, var version]:
        bool ok = Updater.IsGenuine(file, Version.Parse(version), File.ReadAllText(file + ".sig").Trim(), Updater.PublicKey);
        Console.WriteLine(ok ? "genuine" : "NOT genuine");
        return ok ? 0 : 1;
    default:
        Console.Error.WriteLine("key | sign <file> <version> | check <file> <version>");
        return 2;
}
