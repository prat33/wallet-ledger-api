namespace Wallet.Application.Common;

public sealed class NotFoundException(string resource, object id)
    : Exception($"{resource} '{id}' was not found.");

/// <summary>
/// Another request changed the same account between our read and our write, and we ran out of
/// retries. The client can safely retry with the same idempotency key.
/// </summary>
public sealed class ConcurrencyConflictException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>A concurrent request with the same idempotency key committed first.</summary>
public sealed class DuplicateIdempotencyKeyException(Exception? inner = null)
    : Exception("A request with this idempotency key was committed concurrently.", inner);

/// <summary>The idempotency key was already used for a different request.</summary>
public sealed class IdempotencyKeyReusedException(string key)
    : Exception($"Idempotency key '{key}' was already used with a different request.");

/// <summary>A message was handled concurrently by another copy of the same consumer.</summary>
public sealed class DuplicateMessageException(Exception? inner = null)
    : Exception("This message was already processed.", inner);
