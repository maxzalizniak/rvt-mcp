namespace RvtMcp.Plugin
{
    public interface IRevitCommand
    {
        string Name { get; }
        string Description { get; }
        string ParametersSchema { get; }
        CommandResult Execute(Autodesk.Revit.UI.UIApplication app, string paramsJson);
    }

    public class CommandResult
    {
        public bool Success { get; set; }
        public object Data { get; set; }
        public string Error { get; set; }
        public string ErrorCode { get; set; }
        public System.Threading.Tasks.Task<CommandResult> DeferredTask { get; private set; }

        public bool IsDeferred => DeferredTask != null;

        public static CommandResult Ok(object data) =>
            new CommandResult { Success = true, Data = data };

        public static CommandResult Fail(string error, string errorCode = null, object data = null) =>
            new CommandResult { Success = false, Error = error, ErrorCode = errorCode, Data = data };

        public static CommandResult Defer(System.Threading.Tasks.Task<CommandResult> task) =>
            new CommandResult { DeferredTask = task };
    }
}
