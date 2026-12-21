using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace JobTracker.Tests.Infrastructure;

/// <summary>
/// A software WebAuthn authenticator (ES256, "none" attestation) that produces the same JSON a browser's
/// PublicKeyCredential.toJSON() would. It lets tests drive the real passkey registration and sign-in code.
/// </summary>
public sealed class SoftwareAuthenticator : IDisposable
{
    private static readonly string[] Transports = ["internal"];
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private uint _signCount;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    public string RpId { get; init; } = "localhost";

    public string Origin { get; init; } = "https://localhost";

    public bool UserVerified { get; set; } = true;

    private static string B64(byte[] bytes) => WebEncoders.Base64UrlEncode(bytes);

    /// <summary>Builds the credential JSON for a registration ceremony, given the options JSON the server returned.</summary>
    public (string CredentialJson, string UserHandle) Register(string creationOptionsJson)
    {
        using var options = JsonDocument.Parse(creationOptionsJson);
        var root = options.RootElement;
        var challenge = root.GetProperty("challenge").GetString()!;
        var userHandle = root.GetProperty("user").GetProperty("id").GetString()!;

        var parameters = _key.ExportParameters(false);
        var cose = new CborWriter(CborConformanceMode.Ctap2Canonical);
        cose.WriteStartMap(5);
        cose.WriteInt32(1); cose.WriteInt32(2);        // kty: EC2
        cose.WriteInt32(3); cose.WriteInt32(-7);       // alg: ES256
        cose.WriteInt32(-1); cose.WriteInt32(1);       // crv: P-256
        cose.WriteInt32(-2); cose.WriteByteString(parameters.Q.X!);
        cose.WriteInt32(-3); cose.WriteByteString(parameters.Q.Y!);
        cose.WriteEndMap();

        using var authData = new MemoryStream();
        authData.Write(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)));
        authData.WriteByte(Flags(attested: true));
        authData.Write(CountBytes());
        authData.Write(new byte[16]);                  // AAGUID
        authData.Write([(byte)(CredentialId.Length >> 8), (byte)CredentialId.Length]);
        authData.Write(CredentialId);
        authData.Write(cose.Encode());

        var attestation = new CborWriter(CborConformanceMode.Ctap2Canonical);
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt"); attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt"); attestation.WriteStartMap(0); attestation.WriteEndMap();
        attestation.WriteTextString("authData"); attestation.WriteByteString(authData.ToArray());
        attestation.WriteEndMap();

        var clientData = ClientData("webauthn.create", challenge);
        var json = JsonSerializer.Serialize(new
        {
            id = B64(CredentialId),
            rawId = B64(CredentialId),
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = B64(clientData),
                attestationObject = B64(attestation.Encode()),
                transports = Transports,
            },
        });
        return (json, userHandle);
    }

    /// <summary>Builds the credential JSON for a sign-in ceremony, given the options JSON the server returned.</summary>
    public string Assert(string requestOptionsJson, string userHandle)
    {
        using var options = JsonDocument.Parse(requestOptionsJson);
        var challenge = options.RootElement.GetProperty("challenge").GetString()!;

        using var authData = new MemoryStream();
        authData.Write(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)));
        authData.WriteByte(Flags(attested: false));
        authData.Write(CountBytes());
        var authenticatorData = authData.ToArray();

        var clientData = ClientData("webauthn.get", challenge);
        var signedData = authenticatorData.Concat(SHA256.HashData(clientData)).ToArray();
        var signature = _key.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return JsonSerializer.Serialize(new
        {
            id = B64(CredentialId),
            rawId = B64(CredentialId),
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = B64(clientData),
                authenticatorData = B64(authenticatorData),
                signature = B64(signature),
                userHandle,
            },
        });
    }

    public void Dispose() => _key.Dispose();

    private byte Flags(bool attested) => (byte)(0x01 | (UserVerified ? 0x04 : 0) | (attested ? 0x40 : 0));

    private byte[] CountBytes()
    {
        _signCount++;
        return [(byte)(_signCount >> 24), (byte)(_signCount >> 16), (byte)(_signCount >> 8), (byte)_signCount];
    }

    private byte[] ClientData(string type, string challenge) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        type,
        challenge,
        origin = Origin,
        crossOrigin = false,
    }));
}
