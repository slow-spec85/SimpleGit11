namespace SimpleGit11.Models;

public enum MessageEditorOperation { Commit, Tag, Combine, Amend }

public sealed record MessageEditorRequest(string RepositoryPath, MessageEditorOperation Operation,
    IReadOnlyList<string> Revisions, string Subject = "");
