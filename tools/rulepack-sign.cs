#:property PublishAot=false
// Standalone offline rule-pack signing CLI for openPCManager (.NET 11 file-based app).
// NOT part of OpenPCManager.slnx and NEVER distributed inside portable or installer packages.
// Private signing keys must ALWAYS be stored outside the git repository.

using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

const int EnvelopeSchemaVersion = 1;
const int PayloadSchemaVersion = 1;
const string SignatureAlgorithm = "ECDSA-P256-SHA256";
const string DomainPrefix = "openPCManager-rule-pack-v1\n";
const int MaxEnvelopeBytes = 1024 * 1024;
const int MaxPayloadBytes = 768 * 1024;
const int P256IeeeSignatureLength = 64;

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    AllowTrailingCommas = false,
};

var prettyJsonOptions = new JsonSerializerOptions(jsonOptions) { WriteIndented = true };

if (args.Length < 1)
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  rulepack-sign keygen <privateKeyPemOut> <publicKeyPemOut> [repoRoot]");
    Console.Error.WriteLine("  rulepack-sign sign <privateKeyPem> <keyId> <revision> <rulesVersion> <choicesJson> <iniPath> <outPackPath> <validDays> [minAppVersion]");
    Console.Error.WriteLine("  rulepack-sign verify <packPath> <publicKeyPem>");
    return 2;
}

static bool IsUnderDirectory(string candidatePath, string directoryPath)
{
    var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    return string.Equals(fullCandidate, fullDir, StringComparison.OrdinalIgnoreCase)
        || fullCandidate.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

static byte[] BuildSignedMessage(ReadOnlySpan<byte> payloadBytes)
{
    var prefix = Encoding.UTF8.GetBytes(DomainPrefix);
    var message = new byte[prefix.Length + payloadBytes.Length];
    prefix.CopyTo(message, 0);
    payloadBytes.CopyTo(message.AsSpan(prefix.Length));
    return message;
}

static void RestrictPrivateKeyAcl(string path)
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    var info = new FileInfo(path);
    var security = new FileSecurity();
    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    var currentUser = WindowsIdentity.GetCurrent().User;
    if (currentUser is not null)
    {
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));
    }

    security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
    security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
    info.SetAccessControl(security);
}

try
{
    var command = args[0].ToLowerInvariant();
    switch (command)
    {
        case "keygen":
        {
            if (args.Length is < 3 or > 4)
            {
                Console.Error.WriteLine("keygen requires <privateKeyPemOut> <publicKeyPemOut> [repoRoot]");
                return 2;
            }

            var privOut = Path.GetFullPath(args[1]);
            var pubOut = Path.GetFullPath(args[2]);
            var repoRoot = args.Length == 4 ? args[3] : Directory.GetCurrentDirectory();

            if (IsUnderDirectory(privOut, repoRoot))
            {
                Console.Error.WriteLine("REFUSED: Private signing key must NOT be written inside the repository directory.");
                return 3;
            }

            if (string.Equals(privOut, pubOut, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("REFUSED: Private and public key output paths must differ.");
                return 2;
            }

            if (File.Exists(privOut) || File.Exists(pubOut))
            {
                Console.Error.WriteLine("REFUSED: Output key file already exists; refusing to overwrite.");
                return 3;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(privOut)!);
            Directory.CreateDirectory(Path.GetDirectoryName(pubOut)!);

            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var privBytes = new UTF8Encoding(false).GetBytes(ecdsa.ExportPkcs8PrivateKeyPem());
            var pubBytes = new UTF8Encoding(false).GetBytes(ecdsa.ExportSubjectPublicKeyInfoPem());

            var privCreated = false;
            try
            {
                using (var privFs = new FileStream(privOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    privCreated = true;
                    privFs.Write(privBytes);
                    privFs.Flush(flushToDisk: true);
                }

                RestrictPrivateKeyAcl(privOut);

                using (var pubFs = new FileStream(pubOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    pubFs.Write(pubBytes);
                    pubFs.Flush(flushToDisk: true);
                }
            }
            catch
            {
                if (privCreated)
                {
                    try { File.Delete(privOut); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }

                throw;
            }

            Console.WriteLine($"Generated ECDSA P-256 keypair.");
            Console.WriteLine($"  Public key:  {pubOut}");
            Console.WriteLine($"  Private key: saved outside repository (not printed).");
            return 0;
        }

        case "sign":
        {
            if (args.Length is < 9 or > 10)
            {
                Console.Error.WriteLine("sign requires <privateKeyPem> <keyId> <revision> <rulesVersion> <choicesJson> <iniPath> <outPackPath> <validDays> [minAppVersion]");
                return 2;
            }

            var privPath = args[1];
            var keyId = args[2].Trim();
            if (!int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var revision) || revision < 1)
            {
                Console.Error.WriteLine("Invalid revision integer.");
                return 2;
            }

            var rulesVersion = args[4].Trim();
            var choicesPath = args[5];
            var iniPath = args[6];
            var outPackPath = Path.GetFullPath(args[7]);
            if (!int.TryParse(args[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out var validDays) || validDays is < 1 or > 3650)
            {
                Console.Error.WriteLine("validDays must be between 1 and 3650.");
                return 2;
            }

            var minAppVersion = args.Length == 10 && !string.IsNullOrWhiteSpace(args[9]) ? args[9].Trim() : null;

            var choices = JsonSerializer.Deserialize<List<RulePackChoiceDto>>(File.ReadAllText(choicesPath), jsonOptions);
            if (choices is null || choices.Count == 0)
            {
                Console.Error.WriteLine("choicesJson must contain at least one rule choice.");
                return 2;
            }

            var ini = File.ReadAllText(iniPath);
            if (string.IsNullOrWhiteSpace(ini))
            {
                Console.Error.WriteLine("iniPath is empty.");
                return 2;
            }

            var now = DateTimeOffset.UtcNow;
            var payload = new RulePackPayloadDto(
                PayloadSchemaVersion,
                revision,
                rulesVersion,
                now,
                now.AddDays(validDays),
                minAppVersion,
                choices,
                ini);

            var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, jsonOptions);
            if (payloadBytes.Length > MaxPayloadBytes)
            {
                Console.Error.WriteLine($"Payload exceeds maximum allowed size ({MaxPayloadBytes} bytes).");
                return 2;
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(File.ReadAllText(privPath));
            if (ecdsa.KeySize != 256)
            {
                Console.Error.WriteLine("Private key must be ECDSA P-256.");
                return 2;
            }

            var signature = ecdsa.SignData(
                BuildSignedMessage(payloadBytes),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

            var envelope = new RulePackEnvelopeDto(
                EnvelopeSchemaVersion,
                SignatureAlgorithm,
                keyId,
                Convert.ToBase64String(payloadBytes),
                Convert.ToBase64String(signature));

            var envelopeBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, prettyJsonOptions);
            if (envelopeBytes.Length > MaxEnvelopeBytes)
            {
                Console.Error.WriteLine($"Envelope exceeds maximum allowed size ({MaxEnvelopeBytes} bytes).");
                return 2;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outPackPath)!);
            File.WriteAllBytes(outPackPath, envelopeBytes);
            Console.WriteLine($"Signed rule pack -> {outPackPath} (keyId={keyId}, rev={revision}, rules={choices.Count}, bytes={envelopeBytes.Length})");
            return 0;
        }

        case "verify":
        {
            if (args.Length != 3)
            {
                Console.Error.WriteLine("verify requires <packPath> <publicKeyPem>");
                return 2;
            }

            var envelopeBytes = File.ReadAllBytes(args[1]);
            if (envelopeBytes.Length is 0 or > MaxEnvelopeBytes)
            {
                Console.Error.WriteLine("Invalid envelope size.");
                return 4;
            }

            var envelope = JsonSerializer.Deserialize<RulePackEnvelopeDto>(envelopeBytes, jsonOptions);
            if (envelope is null
                || envelope.SchemaVersion != EnvelopeSchemaVersion
                || !string.Equals(envelope.Algorithm, SignatureAlgorithm, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(envelope.KeyId))
            {
                Console.Error.WriteLine("Invalid envelope fields.");
                return 4;
            }

            var payloadBytes = Convert.FromBase64String(envelope.PayloadBase64);
            var sigBytes = Convert.FromBase64String(envelope.SignatureBase64);
            if (payloadBytes.Length is 0 or > MaxPayloadBytes || sigBytes.Length != P256IeeeSignatureLength)
            {
                Console.Error.WriteLine("Invalid payload or signature length.");
                return 4;
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(File.ReadAllText(args[2]));
            if (ecdsa.KeySize != 256
                || !ecdsa.VerifyData(BuildSignedMessage(payloadBytes), sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                Console.Error.WriteLine("INVALID SIGNATURE.");
                return 5;
            }

            var payload = JsonSerializer.Deserialize<RulePackPayloadDto>(payloadBytes, jsonOptions);
            if (payload is null || payload.SchemaVersion != PayloadSchemaVersion || payload.Choices.Count == 0)
            {
                Console.Error.WriteLine("Invalid payload schema.");
                return 4;
            }

            var now = DateTimeOffset.UtcNow;
            if (now > payload.ExpiresAtUtc)
            {
                Console.Error.WriteLine($"EXPIRED (expired at {payload.ExpiresAtUtc:O}).");
                return 6;
            }

            Console.WriteLine($"VALID (keyId={envelope.KeyId}, rev={payload.Revision}, version={payload.RulesVersion}, rules={payload.Choices.Count}, expires={payload.ExpiresAtUtc:O})");
            return 0;
        }

        default:
            Console.Error.WriteLine($"Unknown command '{command}'. Expected keygen, sign, or verify.");
            return 2;
    }
}
catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or FormatException or ArgumentException)
{
    Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
    return 1;
}

internal sealed record RulePackEnvelopeDto(
    int SchemaVersion,
    string Algorithm,
    string KeyId,
    string PayloadBase64,
    string SignatureBase64);

internal sealed record RulePackChoiceDto(
    string Entry,
    string Id,
    string Risk,
    bool NeedsNetwork,
    string Action = "delete",
    int MinAgeDays = 0);

internal sealed record RulePackPayloadDto(
    int SchemaVersion,
    int Revision,
    string RulesVersion,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? MinAppVersion,
    IReadOnlyList<RulePackChoiceDto> Choices,
    string Winapp2Ini);
