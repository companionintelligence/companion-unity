using System.Runtime.CompilerServices;

// Compass's play-mode tests answer the geo package's requests from an in-memory server (GeoWeb.TransportForTests), so
// nothing is sent anywhere.
[assembly: InternalsVisibleTo("Companion.Apps.Compass.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Compass.Tests")]
