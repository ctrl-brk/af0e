namespace RigCommander.Contracts;

public sealed record ApfRequest(bool Enabled);
public sealed record ApfResponse(bool Ok, bool AudioPeakFilter);
public sealed record ZinResponse(bool Ok, bool Triggered);
public sealed record CwErrorResponse(bool Ok, string Error);
