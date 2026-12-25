using NUnit.Framework;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Gallean.Client.Tests.Game;

[TestFixture]
public class SignatureValidatorTests
{
    private string validPublicKeyHex = null!;
    private string validSignatureHex = null!;
    private byte[] testMessage = null!;

    [SetUp]
    public void Setup()
    {
        // Generate a test Ed25519 key pair
        var keyGen = new Ed25519KeyPairGenerator();
        keyGen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var keyPair = keyGen.GenerateKeyPair();

        // Extract public and private keys
        var publicKey = (Ed25519PublicKeyParameters)keyPair.Public;
        var privateKey = (Ed25519PrivateKeyParameters)keyPair.Private;

        // Convert public key to hex
        validPublicKeyHex = Convert.ToHexStringLower(publicKey.GetEncoded());

        // Create a test message
        testMessage = "test-message-for-signing"u8.ToArray();

        // Sign the message
        var signer = new Ed25519Signer();
        signer.Init(true, privateKey);
        signer.BlockUpdate(testMessage, 0, testMessage.Length);
        byte[] signature = signer.GenerateSignature();

        // Convert signature to hex
        validSignatureHex = Convert.ToHexStringLower(signature);
    }

    [Test]
    public void ValidateSignature_WithValidSignature_ReturnsTrue()
    {
        bool result = SignatureValidator.ValidateSignature(validPublicKeyHex, testMessage, validSignatureHex);
        Assert.That(result, Is.True);
    }

    [Test]
    public void ValidateSignature_WithInvalidSignature_ReturnsFalse()
    {
        // Corrupt the signature
        string invalidSignatureHex = new string(validSignatureHex.ToCharArray().Reverse().ToArray());
        
        bool result = SignatureValidator.ValidateSignature(validPublicKeyHex, testMessage, invalidSignatureHex);
        Assert.That(result, Is.False);
    }

    [Test]
    public void ValidateSignature_WithModifiedMessage_ReturnsFalse()
    {
        // Modify the message
        byte[] modifiedMessage = new byte[testMessage.Length];
        Array.Copy(testMessage, modifiedMessage, testMessage.Length);
        modifiedMessage[0] = (byte)~modifiedMessage[0];

        bool result = SignatureValidator.ValidateSignature(validPublicKeyHex, modifiedMessage, validSignatureHex);
        Assert.That(result, Is.False);
    }

    [Test]
    public void ValidateSignature_WithInvalidPublicKeyLength_ThrowsArgumentException()
    {
        string shortKeyHex = "0123456789abcdef";
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignature(shortKeyHex, testMessage, validSignatureHex));
        
        Assert.That(ex.ParamName, Is.EqualTo("publicKeyHex"));
        Assert.That(ex.Message, Contains.Substring("64 hex characters"));
    }

    [Test]
    public void ValidateSignature_WithInvalidSignatureLength_ThrowsArgumentException()
    {
        string shortSigHex = "0123456789abcdef";
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignature(validPublicKeyHex, testMessage, shortSigHex));
        
        Assert.That(ex.ParamName, Is.EqualTo("signatureHex"));
        Assert.That(ex.Message, Contains.Substring("128 hex characters"));
    }

    [Test]
    public void ValidateSignature_WithNullPublicKey_ThrowsArgumentException()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignature(null!, testMessage, validSignatureHex));
        
        Assert.That(ex.ParamName, Is.EqualTo("publicKeyHex"));
    }

    [Test]
    public void ValidateSignatureBytes_WithValidSignature_ReturnsTrue()
    {
        byte[] publicKeyBytes = Convert.FromHexString(validPublicKeyHex);
        byte[] signatureBytes = Convert.FromHexString(validSignatureHex);
        
        bool result = SignatureValidator.ValidateSignatureBytes(publicKeyBytes, testMessage, signatureBytes);
        Assert.That(result, Is.True);
    }

    [Test]
    public void ValidateSignatureBytes_WithInvalidPublicKeyLength_ThrowsArgumentException()
    {
        byte[] shortKey = new byte[16];
        byte[] signatureBytes = Convert.FromHexString(validSignatureHex);
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignatureBytes(shortKey, testMessage, signatureBytes));
        
        Assert.That(ex.ParamName, Is.EqualTo("publicKey"));
        Assert.That(ex.Message, Contains.Substring("32 bytes"));
    }

    [Test]
    public void ValidateSignatureBytes_WithInvalidSignatureLength_ThrowsArgumentException()
    {
        byte[] publicKeyBytes = Convert.FromHexString(validPublicKeyHex);
        byte[] shortSig = new byte[32];
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignatureBytes(publicKeyBytes, testMessage, shortSig));
        
        Assert.That(ex.ParamName, Is.EqualTo("signature"));
        Assert.That(ex.Message, Contains.Substring("64 bytes"));
    }

    [Test]
    public void ValidateSignatureBytes_WithNullPublicKey_ThrowsArgumentException()
    {
        byte[] signatureBytes = Convert.FromHexString(validSignatureHex);
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignatureBytes(null!, testMessage, signatureBytes));
        
        Assert.That(ex.ParamName, Is.EqualTo("publicKey"));
    }

    [Test]
    public void ValidateSignatureBytes_WithNullSignature_ThrowsArgumentException()
    {
        byte[] publicKeyBytes = Convert.FromHexString(validPublicKeyHex);
        
        var ex = Assert.Throws<ArgumentException>(() =>
            SignatureValidator.ValidateSignatureBytes(publicKeyBytes, testMessage, null!));
        
        Assert.That(ex.ParamName, Is.EqualTo("signature"));
    }

    [Test]
    public void ValidateSignature_WithEmptyMessage_ReturnsExpectedResult()
    {
        // This test verifies that empty messages can be signed and verified
        byte[] emptyMessage = Array.Empty<byte>();
        
        // Generate signature for empty message
        var keyGen = new Ed25519KeyPairGenerator();
        keyGen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var keyPair = keyGen.GenerateKeyPair();

        var publicKey = (Ed25519PublicKeyParameters)keyPair.Public;
        var privateKey = (Ed25519PrivateKeyParameters)keyPair.Private;

        var signer = new Ed25519Signer();
        signer.Init(true, privateKey);
        signer.BlockUpdate(emptyMessage, 0, emptyMessage.Length);
        byte[] signature = signer.GenerateSignature();

        string pubKeyHex = Convert.ToHexStringLower(publicKey.GetEncoded());
        string sigHex = Convert.ToHexStringLower(signature);

        bool result = SignatureValidator.ValidateSignature(pubKeyHex, emptyMessage, sigHex);
        Assert.That(result, Is.True);
    }
}
