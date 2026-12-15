using FluentResults;

namespace Qlarissa.Application;

/// <summary>The requested entity does not exist.</summary>
public sealed class NotFoundError(string message) : Error(message);

/// <summary>The caller's identity could not be resolved to a known user.</summary>
public sealed class UnauthenticatedError(string message) : Error(message);
