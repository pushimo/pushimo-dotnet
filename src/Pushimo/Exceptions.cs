using System;
using System.Collections.Generic;

namespace Pushimo
{
    /// <summary>
    /// Base class of every error thrown by the SDK. <see cref="Exception.Message"/> is the API's message
    /// when there is one: plain English, safe to show.
    /// </summary>
    public class PushimoException : Exception
    {
        /// <summary>Creates an error.</summary>
        public PushimoException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null, Exception? innerException = null)
            : base(message, innerException)
        {
            Code = code;
            HttpStatus = httpStatus;
            Details = details ?? new Dictionary<string, object?>();
            RequestId = requestId;
            RetryAfter = retryAfter;
            Quota = quota;
        }

        /// <summary>API error code (<c>quota_exceeded</c>…) or an SDK code (<c>timeout</c>…).</summary>
        public string Code { get; }

        /// <summary>HTTP status, or null for local and network errors.</summary>
        public int? HttpStatus { get; }

        /// <summary><c>error.details</c> from the API (strings, numbers, booleans).</summary>
        public IReadOnlyDictionary<string, object?> Details { get; }

        /// <summary>Request id, to give to support.</summary>
        public string? RequestId { get; }

        /// <summary>Seconds to wait, from <c>Retry-After</c>.</summary>
        public int? RetryAfter { get; }

        /// <summary>Quota headers sent with the error, if any.</summary>
        public Quota? Quota { get; }

        /// <summary>The field the error is about, when the API or the SDK named one.</summary>
        public string? Field => Details.TryGetValue("field", out var f) ? f as string : null;
    }

    /// <summary>Invalid client options (thrown before any request).</summary>
    public class PushimoConfigurationException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoConfigurationException(string message, string code) : base(message, code) { }
    }

    /// <summary>A parameter is invalid: HTTP 400, 413, 422, or rejected locally.</summary>
    public class PushimoValidationException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoValidationException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>401: the API key is missing, malformed or unknown.</summary>
    public class PushimoAuthenticationException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoAuthenticationException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>403: key revoked, account suspended, or credential not allowed here.</summary>
    public class PushimoPermissionDeniedException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoPermissionDeniedException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>402: the monthly quota is used up. Not retried.</summary>
    public class PushimoQuotaExceededException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoQuotaExceededException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>404 or 405: usually a wrong base URL.</summary>
    public class PushimoNotFoundException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoNotFoundException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>409: the same request or dedupe key is still being processed.</summary>
    public class PushimoConflictException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoConflictException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>429: too many requests. See <see cref="PushimoException.RetryAfter"/>.</summary>
    public class PushimoRateLimitException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoRateLimitException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>5xx, or a response the SDK could not read.</summary>
    public class PushimoServerException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoServerException(string message, string code, int? httpStatus = null, IReadOnlyDictionary<string, object?>? details = null,
            string? requestId = null, int? retryAfter = null, Quota? quota = null)
            : base(message, code, httpStatus, details, requestId, retryAfter, quota) { }
    }

    /// <summary>The API could not be reached (DNS, TCP or TLS failure).</summary>
    public class PushimoConnectionException : PushimoException
    {
        /// <summary>Creates an error.</summary>
        public PushimoConnectionException(string message, string code, Exception? innerException = null)
            : base(message, code, innerException: innerException) { }
    }

    /// <summary>The request timed out.</summary>
    public class PushimoTimeoutException : PushimoConnectionException
    {
        /// <summary>Creates an error.</summary>
        public PushimoTimeoutException(string message, Exception? innerException = null)
            : base(message, "timeout", innerException) { }
    }
}
