using FluentResults;

namespace Qlarissa.Application;

/// <summary>The requested entity does not exist.</summary>
public sealed class NotFoundError(string message) : Error(message);

/// <summary>The caller's identity could not be resolved to a known user.</summary>
public sealed class UnauthenticatedError(string message) : Error(message);

/// <summary>The acting user is not allowed to perform the operation (for example, a non-reviewer trying to approve a correction request).</summary>
public sealed class ForbiddenError(string message) : Error(message);

/// <summary>The operation is not possible in the entity's current state (for example, changing a correction request that is already closed).</summary>
public sealed class ConflictError(string message) : Error(message);

/// <summary>The supplied input violates a business rule (for example, a negative price or an empty message).</summary>
public sealed class ValidationError(string message) : Error(message);
