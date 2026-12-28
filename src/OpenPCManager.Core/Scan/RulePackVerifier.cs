using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

/// <summary>
/// Fail-closed verifier for signed rule packs. Verifies ECDSA-P256-SHA256 over the
/// domain-separated payload bytes BEFORE deserializing payload JSON or parsing Winapp2 INI.
/// </summary>
public static class RulePackVerifier
{
    private const int P256IeeeSignatureLength = 64;
    private static readonly TimeSpan MaxFutureSkew = TimeSpan.FromMinutes(5);
    private static readonly byte[] DomainPrefixBytes = Encoding.UTF8.GetBytes(RulePackPolicy.DomainPrefix);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16,
        AllowTrailingCommas = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static RulePackVerificationResult VerifyAndBuild(
        ReadOnlySpan<byte> envelopeBytes,
        IReadOnlyDictionary<string, string> trustedKeysPem,
        StrictWinapp2RuleParser strictParser,
        IReadOnlySet<string> protectedCoreRuleIds,
        TimeProvider clock,
        int minExclusiveRevision = RulePackPolicy.BuiltInRevision,
        int? minInclusiveRevision = null)
    {
        ArgumentNullException.ThrowIfNull(trustedKeysPem);
        ArgumentNullException.ThrowIfNull(strictParser);
        ArgumentNullException.ThrowIfNull(protectedCoreRuleIds);
        ArgumentNullException.ThrowIfNull(clock);

        if (envelopeBytes.IsEmpty)
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Empty rule pack envelope.");
        }

        if (envelopeBytes.Length > RulePackPolicy.MaxEnvelopeBytes)
        {
            return new(RulePackStatus.TooLarge, Detail: "Rule pack envelope exceeds maximum size.");
        }

        RulePackEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<RulePackEnvelope>(envelopeBytes, JsonOptions);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Malformed rule pack envelope JSON.");
        }

        if (envelope is null
            || envelope.SchemaVersion != RulePackPolicy.EnvelopeSchemaVersion
            || !string.Equals(envelope.Algorithm, RulePackPolicy.SignatureAlgorithm, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(envelope.KeyId)
            || string.IsNullOrWhiteSpace(envelope.PayloadBase64)
            || string.IsNullOrWhiteSpace(envelope.SignatureBase64))
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Invalid rule pack envelope fields.");
        }

        if (!trustedKeysPem.TryGetValue(envelope.KeyId, out var publicKeyPem) || string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return new(RulePackStatus.UntrustedKey, Detail: $"Unknown signing key id '{envelope.KeyId}'.");
        }

        byte[] payloadBytes;
        byte[] signatureBytes;
        try
        {
            payloadBytes = Convert.FromBase64String(envelope.PayloadBase64);
            signatureBytes = Convert.FromBase64String(envelope.SignatureBase64);
        }
        catch (FormatException)
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Invalid base64 encoding in envelope.");
        }

        if (payloadBytes.Length == 0 || payloadBytes.Length > RulePackPolicy.MaxPayloadBytes)
        {
            return new(RulePackStatus.TooLarge, Detail: "Rule pack payload size is out of bounds.");
        }

        if (signatureBytes.Length != P256IeeeSignatureLength)
        {
            return new(RulePackStatus.InvalidSignature, Detail: "Invalid signature length.");
        }

        var message = BuildSignedMessage(payloadBytes);
        bool signatureValid;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            signatureValid = ecdsa.KeySize == 256
                && ecdsa.VerifyData(message, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            return new(RulePackStatus.UntrustedKey, Detail: "Trusted public key could not be loaded.");
        }

        if (!signatureValid)
        {
            return new(RulePackStatus.InvalidSignature, Detail: "Rule pack signature verification failed.");
        }

        // Only deserialize payload JSON after the ECDSA signature is cryptographically verified.
        RulePackPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<RulePackPayload>(payloadBytes, JsonOptions);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Malformed rule pack payload JSON.");
        }

        if (payload is null
            || payload.SchemaVersion != RulePackPolicy.PayloadSchemaVersion
            || !RulePackPolicy.IsSafeRulesVersion(payload.RulesVersion)
            || payload.Choices is null
            || payload.Choices.Count == 0
            || payload.Choices.Count > RulePackPolicy.MaxChoices
            || string.IsNullOrWhiteSpace(payload.Winapp2Ini))
        {
            return new(RulePackStatus.InvalidFormat, Detail: "Invalid rule pack payload fields.");
        }

        var now = clock.GetUtcNow();
        if (payload.IssuedAtUtc > now + MaxFutureSkew)
        {
            return new(RulePackStatus.FutureDated, Detail: "Rule pack issue time is in the future.");
        }

        if (payload.ExpiresAtUtc <= payload.IssuedAtUtc || now > payload.ExpiresAtUtc)
        {
            return new(RulePackStatus.Expired, Detail: "Rule pack has expired.");
        }

        if (payload.Revision <= minExclusiveRevision
            || (minInclusiveRevision is { } minInc && payload.Revision < minInc))
        {
            return new(RulePackStatus.Downgrade, Detail: "Rule pack revision is older than required.");
        }

        if (!string.IsNullOrWhiteSpace(payload.MinAppVersion))
        {
            if (!Version.TryParse(payload.MinAppVersion.Trim(), out var requiredAppVersion))
            {
                return new(RulePackStatus.UnsupportedContent, Detail: "Rule pack declares an invalid minimum app version.");
            }

            var currentVersion = typeof(RulePackVerifier).Assembly.GetName().Version ?? new Version(0, 0, 0);
            if (currentVersion < requiredAppVersion)
            {
                return new(RulePackStatus.UnsupportedContent, Detail: $"Rule pack requires app version {requiredAppVersion}.");
            }
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var choice in payload.Choices)
        {
            if (choice is null
                || string.IsNullOrWhiteSpace(choice.Entry)
                || !RulePackPolicy.IsSafeRuleId(choice.Id)
                || !seenIds.Add(choice.Id)
                || !seenEntries.Add(choice.Entry.Trim())
                || protectedCoreRuleIds.Contains(choice.Id)
                || choice.Risk is not (Risk.Low or Risk.Review)
                || choice.Action is not (CleanAction.Delete or CleanAction.Quarantine)
                || choice.MinAgeDays is < 0 or > RulePackPolicy.MaxMinAgeDays)
            {
                return new(RulePackStatus.UnsupportedContent, Detail: "Rule pack contains an invalid or protected rule entry.");
            }
        }

        if (!strictParser(payload.Winapp2Ini, payload.Choices, out var parsedRules, out var parseError)
            || parsedRules is null
            || parsedRules.Count != payload.Choices.Count)
        {
            return new(RulePackStatus.UnsupportedContent, Detail: parseError ?? "Rule pack INI content failed strict validation.");
        }

        foreach (var rule in parsedRules)
        {
            if (rule.Targets.Count == 0 || rule.Targets.Any(t => !RulePackPolicy.IsSafeRuleTarget(t)))
            {
                return new(RulePackStatus.UnsafeTarget, Detail: $"Rule '{rule.Id}' targets a sensitive or invalid location.");
            }
        }

        var payloadSha256 = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));
        var metadata = new RulePackMetadata(
            envelope.KeyId,
            payload.Revision,
            payload.RulesVersion,
            payload.IssuedAtUtc,
            payload.ExpiresAtUtc,
            parsedRules.Count,
            payloadSha256);

        return new(RulePackStatus.Ok, new VerifiedRulePack(metadata, parsedRules));
    }

    internal static byte[] BuildSignedMessage(ReadOnlySpan<byte> payloadBytes)
    {
        var message = new byte[DomainPrefixBytes.Length + payloadBytes.Length];
        DomainPrefixBytes.CopyTo(message, 0);
        payloadBytes.CopyTo(message.AsSpan(DomainPrefixBytes.Length));
        return message;
    }
}

/// <summary>
/// Signs rule pack payloads using a caller-supplied ECDSA P-256 private key.
/// Never stores or reads private keys from disk or repository.
/// </summary>
public static class RulePackSigner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static byte[] Sign(RulePackPayload payload, ECDsa privateKey, string keyId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(privateKey);
        if (string.IsNullOrWhiteSpace(keyId))
        {
            throw new ArgumentException("Signing key id is required.", nameof(keyId));
        }

        if (privateKey.KeySize != 256)
        {
            throw new ArgumentException("An ECDSA P-256 key is required.", nameof(privateKey));
        }

        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var message = RulePackVerifier.BuildSignedMessage(payloadBytes);
        var signature = privateKey.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = new RulePackEnvelope(
            RulePackPolicy.EnvelopeSchemaVersion,
            RulePackPolicy.SignatureAlgorithm,
            keyId,
            Convert.ToBase64String(payloadBytes),
            Convert.ToBase64String(signature));

        return JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
    }
}
