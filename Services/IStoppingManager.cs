using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Onec.DebugAdapter.DebugServer;

namespace Onec.DebugAdapter.Services
{
    public interface IStoppingManager
    {
        void Run(DebugProtocolClient client, CancellationToken cancellationToken);
        Task<SetBreakpointsResponse> SetBreakpoints(SetBreakpointsArguments args);
        Task<SetExceptionBreakpointsResponse> SetExceptionBreakpoints(SetExceptionBreakpointsArguments args);
        Task<StackTraceResponse> GetCallStack(StackTraceArguments args);
        Task<RdbgStepResponse?> Step(int threadId, DebugStepAction action);
        void ThreadResumed(int threadId);
        /// <summary>Продолжает остановленные предметы, кроме перечисленных.</summary>
        Task ResumeStopped(IReadOnlySet<string> exceptTargetIds);
        ScopesResponse GetScopes(ScopesArguments args);
        Task<VariablesResponse> GetVariables(VariablesArguments args);
        Task<EvaluateResponse> Evaluate(EvaluateArguments args);
        Task<SetVariableResponse> SetVariable(SetVariableArguments args);
    }
}
