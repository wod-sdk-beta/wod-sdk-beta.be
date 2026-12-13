using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace WoD.Sdk.Beta.Be.Foundation.Security;

/// <summary>Default <see cref="ISealService"/> — keeps the master key (KEK) in memory and wraps/unwraps data keys with AES-256-GCM.</summary>
/// <remarks>
/// Flow: <see cref="Unseal"/> reads the KEK once through <see cref="IMasterKeyBroker.Read"/> and holds it in a single private buffer; wrap/unwrap then run AES-GCM under that key. The source of the key is abstracted, so the same keeper works with env vars, a KMS, or an HSM. The key is cleared from memory on <see cref="Dispose"/>; no key material is ever logged. Register as a singleton (the unsealed key must outlive a request).
///   - a reader-writer lock guards the buffer: wrap and unwrap read under it, unseal and dispose write, so concurrent unseals load the key once and dispose never clears it under a running wrap
///   - the lock is never disposed: a keeper that was disposed answers sealed, not <see cref="ObjectDisposedException"/>
/// </remarks>
internal sealed partial class SealService : ISealService, IDisposable
{
    private readonly IMasterKeyBroker _keyBroker;
    private readonly ILogger<SealService> _logger;
    private readonly AesGcmCipher _cipher;
    private readonly ReaderWriterLockSlim _keyLock = new();
    private volatile byte[]? _masterKey;

    /// <summary>Initializes the keeper over its key source.</summary>
    /// <param name="keyBroker">Where the master key is read from.</param>
    /// <param name="logger">Receives the unseal outcome, never key material.</param>
    public SealService(IMasterKeyBroker keyBroker, ILogger<SealService> logger)
        : this(keyBroker, logger, new AesGcmCipher())
    {
    }

    /// <summary>Initializes the keeper with its own cipher; the container never picks it, so a test can hold a wrap open.</summary>
    /// <param name="keyBroker">Where the master key is read from.</param>
    /// <param name="logger">Receives the unseal outcome, never key material.</param>
    /// <param name="cipher">The primitive the wrap and unwrap run under the key.</param>
    internal SealService(IMasterKeyBroker keyBroker, ILogger<SealService> logger, AesGcmCipher cipher)
    {
        _keyBroker = keyBroker;
        _logger = logger;
        _cipher = cipher;
    }

    /// <inheritdoc />
    public bool IsSealed => _masterKey is null;

    /// <inheritdoc />
    public void Unseal()
    {
        if (!IsSealed)
            return;

        bool loaded;
        _keyLock.EnterWriteLock();
        try
        {
            // A caller that queued behind another finds the key loaded and reads nothing.
            loaded = IsSealed && Load();
        }
        finally
        {
            _keyLock.ExitWriteLock();
        }

        if (loaded)
            LogUnsealed();
    }

    /// <inheritdoc />
    public byte[] GenerateDataKey()
    {
        return RandomNumberGenerator.GetBytes(KeySizeConstants.SymmetricKeyBytes);
    }

    /// <inheritdoc />
    public EncryptedPayload WrapDataKey(byte[] dataKey, string associatedData)
    {
        _keyLock.EnterReadLock();
        try
        {
            return _cipher.Encrypt(UnsealedKey(), dataKey, associatedData);
        }
        finally
        {
            _keyLock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public byte[] UnwrapDataKey(EncryptedPayload wrapped, string associatedData)
    {
        _keyLock.EnterReadLock();
        try
        {
            return _cipher.Decrypt(UnsealedKey(), wrapped, associatedData);
        }
        finally
        {
            _keyLock.ExitReadLock();
        }
    }

    /// <summary>Clears the in-memory master key — call on shutdown so key material does not linger in memory; waits for a wrap or unwrap that is running.</summary>
    public void Dispose()
    {
        _keyLock.EnterWriteLock();
        try
        {
            if (_masterKey is { } key)
            {
                CryptographicOperations.ZeroMemory(key);
                _masterKey = null;
            }
        }
        finally
        {
            _keyLock.ExitWriteLock();
        }
    }

    /// <summary>Reads the key through the broker and keeps it; the caller holds the write lock.</summary>
    /// <returns><see langword="true"/> when a key was loaded.</returns>
    /// <exception cref="MasterKeyFormatException">The source holds a key that is malformed.</exception>
    private bool Load()
    {
        var read = _keyBroker.Read();
        if (read.Key is not { } key)
        {
            if (read.Problem == MasterKeyRead.Invalid)
                throw new MasterKeyFormatException($"The master key at '{_keyBroker.Location}' holds no base64 256-bit key.");
            LogNoMasterKey(read.Problem ?? MasterKeyRead.Missing);
            return false;
        }

        _masterKey = key;
        return true;
    }

    private byte[] UnsealedKey()
    {
        return _masterKey ?? throw new InvalidOperationException("Envelope cryptography is sealed — the master key is not loaded.");
    }

    [LoggerMessage(EventId = 7001, Level = LogLevel.Warning, Message = "No master key available ({Problem}) — envelope cryptography remains sealed.")]
    private partial void LogNoMasterKey(string problem);

    [LoggerMessage(EventId = 7002, Level = LogLevel.Information, Message = "Envelope cryptography unsealed.")]
    private partial void LogUnsealed();
}
