namespace SE2.TestFramework.Mcp;

/// <summary>
/// The tool changes the running game, so CallFilter refuses it while the player has their own world open. With
/// parameter names: only a call that has one of them changes something, the others just read.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ChangesWorldAttribute(params string[] parameters) : Attribute
{
    public bool Applies(IEnumerable<string> given) => parameters.Length == 0 || given.Intersect(parameters).Any();
}
