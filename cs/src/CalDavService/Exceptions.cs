using System;

namespace CalDavService;

/// <summary>Base error of the calendar service.</summary>
public class CalDavServiceException : Exception
{
    public CalDavServiceException(string message)
        : base(message)
    {
    }

    public CalDavServiceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public CalDavServiceException(string message, int statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>HTTP status of the failed request, 0 when the failure was not an HTTP status.</summary>
    public int StatusCode { get; }
}

/// <summary>The server answered 412 Precondition Failed, i.e. the event changed since the given ETag.</summary>
public sealed class CalDavPreconditionFailedException : CalDavServiceException
{
    public CalDavPreconditionFailedException(string message)
        : base(message, 412)
    {
    }
}

/// <summary>The requested calendar id is unknown on the server.</summary>
public sealed class CalendarNotFoundException : CalDavServiceException
{
    public CalendarNotFoundException(string calendarId)
        : base($"日历不存在: {calendarId}")
    {
        CalendarId = calendarId;
    }

    public string CalendarId { get; }
}
