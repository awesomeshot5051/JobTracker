namespace JobTracker.Web.Infrastructure;

/// <summary>Operation is "create" (register a passkey) or "request" (use one). FieldName is the form field that receives the credential JSON.</summary>
public sealed record PasskeyButtonModel(string Operation, string Label, string FieldName = "CredentialJson");
