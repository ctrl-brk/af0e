namespace RigCommander.Contracts;

public sealed record AttenuatorRequest(bool Enabled);
public sealed record AttenuatorResponse(bool Ok, bool Attenuator);
public sealed record AttenuatorErrorResponse(bool Ok, string Error);
