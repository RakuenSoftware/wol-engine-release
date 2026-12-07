using System.Runtime.CompilerServices;
using Wol.Engine.Install;

// Existing compiled consumers retain their WolEngine type identities after the portable owners move.
[assembly: TypeForwardedTo(typeof(ContentFormat))]
[assembly: TypeForwardedTo(typeof(ContentReplacements))]
[assembly: TypeForwardedTo(typeof(ContentPackInstaller))]
