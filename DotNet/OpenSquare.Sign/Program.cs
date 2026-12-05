using System;
using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Modding;

namespace OpenSquare.Sign
{
    /// <summary>
    /// ossign: package signing for authors (#361, docs/MODDING.md "Signing").
    ///   keygen KEYFILE --signer NAME     make a new private key (RSA 3072); never overwrites
    ///   fingerprint KEYFILE              print the key's fingerprint, for players to check
    ///   sign FOLDER KEYFILE              write FOLDER/signature.toml
    ///   pack FOLDER OUT.osmod KEYFILE    sign, then pack into a .osmod
    ///   verify PACKAGE [--trusted FILE]  check a .osmod or folder (exit 0 when the signature is valid)
    ///   check PACKAGE [--git] [--require-signature] [--trusted FILE]
    ///                                    the game's checks on a package (see PackageCheck.cs)
    ///   attest PACKAGE.osmod KEYFILE [--game VERSION]
    ///                                    run the game's verification on a package file and print the
    ///                                    result, signed, as the "verified" JSON object of an index entry (#409);
    ///                                    --game checks it for that game version instead of this build's (#592)
    /// Keep the key file outside every package and repository.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var list = new List<string>(args);
            string signer = TakeOption(list, "--signer");
            string trusted = TakeOption(list, "--trusted");
            string game = TakeOption(list, "--game");
            string command = list.Count > 0 ? list[0] : "help";
            try
            {
                switch (command)
                {
                    case "keygen" when list.Count == 2:
                        return KeyGen(list[1], signer);
                    case "fingerprint" when list.Count == 2:
                        ModSigningKey key = ModSigningKey.Load(list[1]);
                        Console.WriteLine($"{key.Signer}: {key.PublicKey.Fingerprint}");
                        return 0;
                    case "sign" when list.Count == 3:
                        CheckOutside(list[2], list[1]);
                        ModPublicKey signed = ModSigning.SignFolder(list[1], ModSigningKey.Load(list[2]));
                        Console.WriteLine($"signed {list[1]} with key {signed.Fingerprint}");
                        return 0;
                    case "pack" when list.Count == 4:
                        CheckOutside(list[3], list[1]);
                        ModSigning.SignAndPack(list[1], list[2], ModSigningKey.Load(list[3]));
                        Console.WriteLine($"packed and signed {list[2]}");
                        return 0;
                    case "verify" when list.Count == 2:
                        return Verify(list[1], trusted);
                    case "attest" when list.Count == 3:
                        return Attest(list[1], list[2], game);
                    case "check" when list.Count >= 2:
                        bool git = list.Remove("--git");
                        bool requireSignature = list.Remove("--require-signature");
                        if (list.Count != 2) goto default;
                        return PackageCheck.Run(list[1], git, requireSignature, trusted);
                    default:
                        Console.Error.WriteLine("usage: ossign keygen KEYFILE --signer NAME | fingerprint KEYFILE | sign FOLDER KEYFILE | pack FOLDER OUT.osmod KEYFILE | verify PACKAGE [--trusted FILE] | check PACKAGE [--git] [--require-signature] [--trusted FILE] | attest PACKAGE.osmod KEYFILE [--game VERSION]");
                        return 2;
                }
            }
            catch (ModException e)
            {
                Console.Error.WriteLine("ossign: " + e.Message);
                return 1;
            }
            catch (IOException e)
            {
                Console.Error.WriteLine("ossign: " + e.Message);
                return 1;
            }
        }

        static int KeyGen(string path, string signer)
        {
            if (string.IsNullOrWhiteSpace(signer))
            {
                Console.Error.WriteLine("ossign: keygen needs --signer \"Your name\"");
                return 2;
            }

            ModSigningKey key = ModSigningKey.Generate(signer);
            key.Save(path);
            Console.WriteLine($"wrote {path}. Keep it private and backed up, outside every package and repository.");
            Console.WriteLine($"fingerprint: {key.PublicKey.Fingerprint}");
            return 0;
        }

        /// <summary>
        /// The repository's check of one package file (#409): <see cref="ModVerification.Verify"/>
        /// on this build, signed with the repository's key for the file's SHA-256.
        /// <paramref name="game"/>, when given, is the game version the manifest is checked against and the
        /// result names (a release made from another build); the checks themselves are this build's.
        /// Prints one line of JSON (the index entry's "verified" object); exit 0 whether it passed or not.
        /// </summary>
        static int Attest(string path, string keyFile, string game)
        {
            SemVersion? gameVersion = null;
            if (game != null)
            {
                if (!SemVersion.TryParse(game, out SemVersion parsed))
                {
                    Console.Error.WriteLine($"ossign: --game takes a game version such as 0.5.0, not \"{game}\"");
                    return 2;
                }

                gameVersion = parsed;
            }

            if (!File.Exists(path))
            {
                Console.Error.WriteLine("ossign: attest takes a .osmod file (the one the index lists)");
                return 2;
            }

            ModSigningKey key = ModSigningKey.Load(keyFile);
            string sha;
            using (FileStream stream = File.OpenRead(path))
            using (System.Security.Cryptography.SHA256 hash = System.Security.Cryptography.SHA256.Create())
            {
                sha = Convert.ToHexString(hash.ComputeHash(stream)).ToLowerInvariant();
            }

            using ModPackage package = ModPackage.Open(path);
            ModVerificationResult result = ModVerification.Verify(package, gameVersion: gameVersion);
            foreach (string f in result.Failures) Console.Error.WriteLine($"{path}: failure: {f}");
            Console.WriteLine(RepositoryVerification.Create(result, sha, key).ToJson());
            return 0;
        }

        static int Verify(string path, string trustedFile)
        {
            ModTrust trust = trustedFile != null ? ModTrust.Load(trustedFile) : ModTrust.GameOnly();
            using ModPackage package = ModPackage.Open(path);
            ModSignatureReport report = ModSigning.Verify(package, trust);
            switch (report.Status)
            {
                case ModSignatureStatus.Trusted:
                    Console.WriteLine($"{package}: signed by a trusted key ({report.TrustedAs}), signer \"{report.Signer}\", key {report.Fingerprint}");
                    return 0;
                case ModSignatureStatus.UnknownKey:
                    Console.WriteLine($"{package}: signed, signer \"{report.Signer}\", key {report.Fingerprint} (not in the trusted keys)");
                    return 0;
                case ModSignatureStatus.Unsigned:
                    Console.WriteLine($"{package}: unsigned");
                    return 1;
                default:
                    Console.WriteLine($"{package}: signature broken: {report.Problem}");
                    return 1;
            }
        }

        /// <summary>Refuses a key file inside the folder being signed.</summary>
        static void CheckOutside(string keyFile, string folder)
        {
            string key = Path.GetFullPath(keyFile);
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (key.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModException($"{keyFile} is inside the package folder; keep the key outside it");
            }
        }

        static string TakeOption(List<string> args, string name)
        {
            int i = args.IndexOf(name);
            if (i < 0 || i + 1 >= args.Count) return null;
            string value = args[i + 1];
            args.RemoveRange(i, 2);
            return value;
        }
    }
}
