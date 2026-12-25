using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Gallean.Client;

/// <summary>
/// Validates Ed25519 signatures for external agent authentication.
/// Extracted into separate class for testability and reusability.
/// </summary>
internal static class SignatureValidator
{
    /// <summary>
    /// Validates an Ed25519 signature for the given message using a public key.
    /// </summary>
    /// <param name="publicKeyHex">Public key in hexadecimal format (64 characters)</param>
    /// <param name="message">The original message bytes that were signed</param>
    /// <param name="signatureHex">The signature in hexadecimal format (128 characters)</param>
    /// <returns>True if the signature is valid, false otherwise</returns>
    /// <exception cref="ArgumentException">Thrown when key or signature format is invalid</exception>
    public static bool ValidateSignature(string publicKeyHex, ReadOnlySpan<byte> message, string signatureHex)
    {
        if (string.IsNullOrEmpty(publicKeyHex) || publicKeyHex.Length != 64)
        {
            throw new ArgumentException("Public key must be 64 hex characters (32 bytes)", nameof(publicKeyHex));
        }

        if (string.IsNullOrEmpty(signatureHex) || signatureHex.Length != 128)
        {
            throw new ArgumentException("Signature must be 128 hex characters (64 bytes)", nameof(signatureHex));
        }

        try
        {
            byte[] publicKey = Convert.FromHexString(publicKeyHex);
            byte[] signature = Convert.FromHexString(signatureHex);

            var publicKeyParams = new Ed25519PublicKeyParameters(publicKey);
            var signer = new Ed25519Signer();
            signer.Init(false, publicKeyParams);
            signer.BlockUpdate(message.ToArray(), 0, message.Length);

            return signer.VerifySignature(signature);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("Invalid hexadecimal format in key or signature", null, ex);
        }
        catch (Exception ex)
        {
            throw new ArgumentException("Failed to validate signature", null, ex);
        }
    }

    /// <summary>
    /// Validates an Ed25519 signature with pre-converted byte arrays.
    /// More efficient for cases where bytes are already available.
    /// </summary>
    public static bool ValidateSignatureBytes(byte[] publicKey, ReadOnlySpan<byte> message, byte[] signature)
    {
        if (publicKey == null || publicKey.Length != 32)
        {
            throw new ArgumentException("Public key must be exactly 32 bytes", nameof(publicKey));
        }

        if (signature == null || signature.Length != 64)
        {
            throw new ArgumentException("Signature must be exactly 64 bytes", nameof(signature));
        }

        try
        {
            var publicKeyParams = new Ed25519PublicKeyParameters(publicKey);
            var signer = new Ed25519Signer();
            signer.Init(false, publicKeyParams);
            signer.BlockUpdate(message.ToArray(), 0, message.Length);

            return signer.VerifySignature(signature);
        }
        catch (Exception ex)
        {
            throw new ArgumentException("Failed to validate signature", null, ex);
        }
    }
}
