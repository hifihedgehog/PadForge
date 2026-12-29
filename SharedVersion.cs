// Single source of truth for AssemblyVersion + AssemblyFileVersion across
// the PadForge solution. Both PadForge.App and PadForge.Engine link this
// file as a shared compile item via <Compile Include="..\SharedVersion.cs">,
// so the two assemblies always ship at the same version number.
//
// For a release, edit the two numbers below. Both assemblies pick up the new
// version on the next build.

using System.Reflection;

[assembly: AssemblyVersion("7.1.1.0")]
[assembly: AssemblyFileVersion("7.1.1.0")]
