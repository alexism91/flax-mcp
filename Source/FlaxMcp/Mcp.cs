using System;

namespace FlaxMcp
{
    /// <summary>Marks a static method as an MCP tool. Parameters become the tool's JSON input schema.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class McpToolAttribute : Attribute
    {
        public string Name;
        public string Description;

        /// <summary>The tool does not modify anything.</summary>
        public bool ReadOnly;

        /// <summary>The tool can delete or overwrite data.</summary>
        public bool Destructive;

        /// <summary>Calling the tool twice with the same arguments has the same effect as calling it once.</summary>
        public bool Idempotent;

        /// <summary>The tool can run arbitrary code or write arbitrary files (hidden when FLAX_MCP_SAFE=1).</summary>
        public bool Unsafe;

        public McpToolAttribute(string name, string description)
        {
            Name = name;
            Description = description;
        }
    }

    /// <summary>Documents a tool parameter in the generated schema.</summary>
    [AttributeUsage(AttributeTargets.Parameter)]
    public sealed class McpParamAttribute : Attribute
    {
        public string Description;

        public McpParamAttribute(string description)
        {
            Description = description;
        }
    }

    /// <summary>Error that is reported to the MCP client as a tool error (isError = true).</summary>
    public class McpException : Exception
    {
        public McpException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Returned by a tool when the work completes over several editor frames.
    /// The server polls <see cref="IsReady"/> on the main thread until it returns true.
    /// </summary>
    public sealed class McpDeferred
    {
        public Func<bool> IsReady;
        public Func<object> GetResult;
        public double TimeoutSeconds = 60;
        public Func<object> OnTimeout;
    }

    /// <summary>Image tool result (screenshots).</summary>
    public sealed class McpImage
    {
        public byte[] Data;
        public string MimeType = "image/png";
        public string Caption;
    }
}
