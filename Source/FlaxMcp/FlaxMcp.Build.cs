using Flax.Build;
using Flax.Build.NativeCpp;

/// <summary>
/// Editor-only module that hosts the Model Context Protocol (MCP) server inside the Flax Editor.
/// </summary>
public class FlaxMcp : GameEditorModule
{
    /// <inheritdoc />
    public override void Init()
    {
        base.Init();

        // C#-only scripting
        BuildNativeCode = false;
    }

    /// <inheritdoc />
    public override void Setup(BuildOptions options)
    {
        base.Setup(options);

        options.ScriptingAPI.IgnoreMissingDocumentationWarnings = true;

        // HttpListener (MCP transport) and XDocument (engine XML docs lookup) live in separate framework assemblies
        options.ScriptingAPI.SystemReferences.Add("System.Net.HttpListener");
        options.ScriptingAPI.SystemReferences.Add("System.Xml.XDocument");
        options.ScriptingAPI.SystemReferences.Add("System.Text.Encoding.Extensions");
        options.ScriptingAPI.SystemReferences.Add("System.Threading.ThreadPool");
    }
}
