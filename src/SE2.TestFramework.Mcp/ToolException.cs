namespace SE2.TestFramework.Mcp;

/// <summary>A problem to tell the model as it is: what went wrong and what to do next.</summary>
internal sealed class ToolException(string message) : Exception(message);
