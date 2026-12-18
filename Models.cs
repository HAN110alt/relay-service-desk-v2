namespace RelayDesk;

public sealed record User(long Id, string Username, string DisplayName, string Role);

public sealed record LoginRequest(string? Username, string? Password);

public sealed record TicketInput(string? Title, string? Description, string? Team, string? Priority);

public sealed record ActionRequest(string? Action, int? Version);

public sealed record TicketView(
    long Id,
    string Title,
    string Description,
    string Team,
    string Priority,
    int Stage,
    int Version,
    long CreatedBy,
    string CreatedByName,
    long? AssigneeId,
    string? AssigneeName,
    string CreatedAt,
    string UpdatedAt
);

public sealed record TicketEvent(
    long Id,
    long TicketId,
    long ActorId,
    string ActorName,
    string Action,
    int? FromStage,
    int? ToStage,
    int? VersionBefore,
    int? VersionAfter,
    string Detail,
    string CreatedAt
);

public sealed record AuditEvent(
    long Id,
    long TicketId,
    string TicketTitle,
    long ActorId,
    string ActorName,
    string Action,
    int? FromStage,
    int? ToStage,
    int? VersionBefore,
    int? VersionAfter,
    string Detail,
    string CreatedAt
);

public sealed record Article(string Code, string Keyword, string Advice);

public sealed record TicketQuery(
    int Page,
    int PageSize,
    int? Stage,
    string? Team,
    string? Priority,
    bool Mine,
    string? Q
);

public sealed record TicketPage(List<TicketView> Items, int Total, int Page, int PageSize);

public sealed record AuditPage(List<AuditEvent> Items, int Total, int Page, int PageSize);

public sealed record Stats(
    int Total,
    int Waiting,
    int InProgress,
    int Resolved,
    Dictionary<string, int> ByTeam
);

public sealed class ApiException : Exception
{
    public int StatusCode { get; }

    public ApiException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}
