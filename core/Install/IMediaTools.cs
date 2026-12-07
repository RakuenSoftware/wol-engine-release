namespace Wol.Engine.Install;

/// <summary>External media conversion and probing, supplied by the host. Arguments remain individual values,
/// never shell command text; the game owns its formats, conversion choices and expected output.</summary>
public interface IMediaTools
{
    string Executable(string name);
    string Run(string executable, params string[] arguments);
}
