namespace PhotoTime.Core.History;

public enum FieldStatus { Verified, Unsupported, NotAuthorized, Failed, Unverified }
public sealed record FieldResult(string Name, FieldStatus Status, string Message);
