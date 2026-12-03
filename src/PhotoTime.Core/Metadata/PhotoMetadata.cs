namespace PhotoTime.Core.Metadata;

public enum ReadState { Available, Missing, Unavailable }
public sealed record MetadataField(ReadState State, string? Value, string? Detail = null);
public enum WriteCapability { Unsupported, NotAuthorized, RequiresVerification }
public sealed record FieldCapability(WriteCapability State, string Reason);

/// <summary>Each store is independent. A known URI or provider flag is not evidence of successful writes.</summary>
public sealed record PhotoMetadata(
    MetadataField ExifOriginal,
    MetadataField ExifOffset,
    MetadataField ExifSubsecond,
    MetadataField FileModified,
    MetadataField AlbumTaken,
    string? MediaUri,
    FieldCapability ExifWrite,
    FieldCapability FileTimeWrite,
    FieldCapability AlbumWrite, long? AlbumTakenMilliseconds = null, long? FileModifiedMilliseconds = null, long? FileSize = null);
