using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Blazor.E2E.Testing.Tasks;

/// <summary>
/// MSBuild task that generates a JSON manifest describing all E2E app projects
/// under test. The manifest includes project paths and, when published, executable details.
/// </summary>
public class GenerateE2EManifest : Task
{
    [Required]
    public ITaskItem[] AppItems { get; set; }

    [Required]
    public string ManifestPath { get; set; }

    [Required]
    public string E2EAppsOutputDir { get; set; }

    [Required]
    public string IsPublished { get; set; }

    public override bool Execute()
    {
        var usePublished = IsPublished.Equals("true", StringComparison.OrdinalIgnoreCase);
        var apps = new StringBuilder();
        var first = true;

        foreach (var item in AppItems)
        {
            var name = item.GetMetadata("Filename");
            var projectPath = item.GetMetadata("FullPath");
            var publicUrl = item.GetMetadata("E2EPublicUrl") ?? "";

            if (!first)
            {
                apps.Append(",");
            }

            first = false;

            apps.Append("\n    \"").Append(Escape(name)).Append("\": {");
            apps.Append("\n      \"projectPath\": \"").Append(Escape(projectPath)).Append("\",");
            apps.Append("\n      \"publicUrl\": \"").Append(Escape(publicUrl)).Append("\",");

            if (usePublished)
            {
                var publishDir = Path.Combine(E2EAppsOutputDir, name);
                var exeSuffix = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : "";
                var appHostPath = Path.Combine(publishDir, name + exeSuffix);
                var appDllPath = Path.Combine(publishDir, name + ".dll");

                string executable;
                string args;

                if (File.Exists(appHostPath))
                {
                    executable = name + exeSuffix;
                    args = "";
                }
                else if (File.Exists(appDllPath))
                {
                    executable = "dotnet";
                    args = name + ".dll";
                }
                else
                {
                    Log.LogError("Could not find published app at '{0}'. Expected '{1}' or '{2}'.",
                        publishDir, appHostPath, appDllPath);
                    return false;
                }

                apps.Append("\n      \"published\": {");
                apps.Append("\n        \"executable\": \"").Append(Escape(executable)).Append("\",");
                apps.Append("\n        \"args\": \"").Append(Escape(args)).Append("\",");
                apps.Append("\n        \"workingDirectory\": \"").Append(Escape(name)).Append("\"");
                apps.Append("\n      },");
            }
            else
            {
                apps.Append("\n      \"published\": null,");
            }

            apps.Append("\n      \"environmentVariables\": {}");
            apps.Append("\n    }");
        }

        var json = "{\n  \"apps\": {" + apps.ToString() + "\n  }\n}";

        Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath));
        File.WriteAllText(ManifestPath, json);
        Log.LogMessage(MessageImportance.High, "Generated E2E manifest: {0}", ManifestPath);
        return true;
    }

    private static string Escape(string s)
    {
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
