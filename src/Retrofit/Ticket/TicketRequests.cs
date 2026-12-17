namespace Retrofit.Ticket;

// Open strings rather than enums: the command owns the vocabulary and limits and answers 422, not a 400.

internal sealed record CreateTicketRequest(string? Title, string? Description, string? Category);

internal sealed record AddCommentRequest(string? Body, bool? Internal);

internal sealed record CloseTicketRequest(string? Resolution);

internal sealed record LinkTicketRequest(string? Type);
