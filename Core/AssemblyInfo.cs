using System.Runtime.CompilerServices;

// Runtime's server sender (Runtime/Server/SvServerHttp.cs) sets SvApiException's internal flags and fields (IsOutcomeUnknown,
// IdempotencyKey, OperationId, Method, Path, RequestId, Attempts, Answer) and reads its parsed answer (Answer) when it
// rebuilds an error. Those members are internal so a game cannot forge them.
[assembly: InternalsVisibleTo("SplatterVault.Runtime")]
