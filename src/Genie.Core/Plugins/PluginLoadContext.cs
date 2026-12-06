using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Genie.Core.Plugins;

/// <summary>
/// Isolated, collectible load context for one plugin DLL. Each plugin gets its
/// own context so it can be unloaded/reloaded and so two plugins can't clash on
/// dependency versions.
///
/// <para><b>Critical:</b> the shared contract assembly
/// (<c>Genie.Plugins.Abstractions</c>) and the framework are deliberately NOT
/// loaded into this context — <see cref="Load"/> returns null for them so they
/// resolve from the host's default context. That makes the plugin's
/// <c>IGeniePlugin</c> the <i>same</i> type as the host's, so the
/// <c>is IGeniePlugin</c> check and casts actually succeed. Loading a private
/// copy here would create a distinct type identity and every cast would fail.</para>
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginPath)
        : base(name: $"plugin:{Path.GetFileNameWithoutExtension(pluginPath)}", isCollectible: true)
        => _resolver = new AssemblyDependencyResolver(pluginPath);

    // A live reference to an unloaded plugin can keep the runtime's image for
    // its path mapped after an update replaces the file. Compare module IDs
    // before registering anything. Most loads keep their normal Assembly.Location.
    public static PluginLoadContext Open(string path, out Assembly assembly)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var metadata = pe.GetMetadataReader();
        var onDisk = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        var context = new PluginLoadContext(path);
        try
        {
            assembly = context.LoadFromAssemblyPath(path);
            if (assembly.ManifestModule.ModuleVersionId == onDisk) return context;
            context.Unload();
            context = new PluginLoadContext(path);
            assembly = context.LoadSnapshot(path, file);
            return context;
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    private Assembly LoadSnapshot(string path, Stream file)
    {
        // Keep Assembly.Location beside the plugin's settings and dependencies.
        // The suffix excludes the snapshot from DLL discovery.
        var snapshot = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName() + ".plugin-image");
        var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                file.Position = 0;
                file.CopyTo(output);
            }
            var lease = new FileStream(snapshot, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);
            Unloading += _ => lease.Dispose();
            return LoadFromAssemblyPath(snapshot);
        }
        catch
        {
            File.Delete(snapshot);
            throw;
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Unify the shared contract with the host (see class remarks). Returning
        // null lets the default context supply the already-loaded copy.
        if (assemblyName.Name == "Genie.Plugins.Abstractions")
            return null;

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is not null ? LoadFromAssemblyPath(path) : null;
    }
}
