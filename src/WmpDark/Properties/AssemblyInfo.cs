using System.Runtime.CompilerServices;

// The equaliser and the audio chain are internal on purpose. The test project measures
// them through this hook instead of making the playback types part of the public API.
[assembly: InternalsVisibleTo("WmpDark.Tests")]
