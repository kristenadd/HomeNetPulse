using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HomeNetPulse.Update
{
    /// What the app and HomeNetPulseUpdater.exe agree on: where Windows builds are published, how
    /// they're signed, and the files an update leaves behind. Compiled into both exes.
    ///
    /// Each release has HomeNetPulse-X.Y.Z-windows.zip (HomeNetPulse.exe and HomeNetPulseUpdater.exe)
    /// and HomeNetPulse-X.Y.Z-windows.zip.sig: an RSA-3072 PKCS#1 v1.5 SHA-256 signature of the zip,
    /// made by the release workflow with the WINDOWS_UPDATE_KEY secret
    /// (openssl dgst -sha256 -sign key.pem). PublicKeyModulus is the public half.
    public static class UpdatePackage
    {
        public const string Repository = "kristenadd/HomeNetPulse";
        public const string AppExe = "HomeNetPulse.exe";
        public const string UpdaterExe = "HomeNetPulseUpdater.exe";

        /// Left beside the app by the updater; the app takes the new updater from it, then deletes both.
        public const string LeftoverZip = "HomeNetPulseUpdate.zip";
        public const string LeftoverSig = "HomeNetPulseUpdate.zip.sig";

        const string PublicKeyModulus =
            "ozhLE1mfjIYdG3XxoY37IaZwKmppCBsVdhfiBI/UKDTWDwJZJswnPhu1i+hRDa5oAGUd/x25yJlkt7folky3lP5PuXbo3+/vuHtd7NY1avpYTcpOnESordtUqsvE+sMjqeVUxkpjB+Tmj7+FxsrrQY96HAm1+J0js+WKdVaMa2h4115qNLDH6tR/PZe0aD3mNcCh92azmgkcvB67H+lMQ6phCiKYbVZ4B4DIlpTiblxHBQS161DJs7CxgEqKLJ/+0mmrShUHAF05oyHFDbhNvgl9T8qCNZ9LFJVII4M+e+gX3U6pIW+pIKdwIKcZseyIc1a6DJx0Wxr9KrgNgKgXkUZHve74qzK980I2SymbqnAeYdghqP26BV/BmU0m9I4MRrsXCHOPC5cKAyayqy5Dsd4Peomg6uqV8HMwgqmYYYAf8zoNo/VzuEfJiqKYWOtU7Rmw4UmU6629aUscb9Nw6iR0TAoFp9IEEXRM46a10EMuMy1wMMZGYxUR8N1kPghR";
        const string PublicKeyExponent = "AQAB";

        /// The app's ID (named events and mutexes are derived from it); Debug builds are a separate app.
#if DEBUG
        public const string AppID = "HomeNetPulse.Debug";
#else
        public const string AppID = "HomeNetPulse";
#endif
        /// Set by the updater to ask the running app to quit.
        public static string QuitEventName => $"Local\\{AppID}.Quit";

        /// Plain X.Y.Z, so a version can never smuggle anything into a URL or path.
        public static bool IsValidVersion(string v) => v != null && Regex.IsMatch(v, @"^\d{1,4}\.\d{1,4}\.\d{1,4}$");

        public static string ZipName(string version) => $"HomeNetPulse-{version}-windows.zip";

        public static Uri ZipUrl(string version)
        {
            if (!IsValidVersion(version)) throw new ArgumentException("Not a version number: " + version);
            return new Uri($"https://github.com/{Repository}/releases/download/v{version}/{ZipName(version)}");
        }

        public static Uri SignatureUrl(string version) => new Uri(ZipUrl(version) + ".sig");

        /// Downloads start at github.com, which redirects release assets to its own download hosts.
        public static bool IsAllowedHost(Uri u) =>
            u != null && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort &&
            (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        public static RSAParameters PublicKey => new RSAParameters
        {
            Modulus = Convert.FromBase64String(PublicKeyModulus),
            Exponent = Convert.FromBase64String(PublicKeyExponent),
        };

        /// True when `signature` is the release key's signature of `data`.
        public static bool Verify(byte[] data, byte[] signature) => Verify(data, signature, PublicKey);

        public static bool Verify(byte[] data, byte[] signature, RSAParameters key)
        {
            if (data == null || signature == null || signature.Length != key.Modulus.Length) return false;
            try
            {
                using (var rsa = new RSACng())
                {
                    rsa.ImportParameters(key);
                    return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (CryptographicException) { return false; }
        }

        public static bool IsNewer(string candidate, string current)
        {
            var a = Parse(candidate); var b = Parse(current);
            for (int i = 0; i < 3; i++) if (a[i] != b[i]) return a[i] > b[i];
            return false;
        }

        /// "1.2.3 (45)" or "1.2.3.45" -> [1, 2, 3]
        public static int[] Parse(string v) => (v ?? "").Split(' ')[0].Split('.')
            .Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0)
            .Concat(new[] { 0, 0, 0 }).Take(3).ToArray();
    }
}
