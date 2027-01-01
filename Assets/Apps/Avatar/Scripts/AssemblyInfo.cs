using System.Runtime.CompilerServices;

// Generate launch prompts using the same compiled template and catalog as the player.
[assembly: InternalsVisibleTo("Companion.Avatar.Editor")]

// The avatar's tests read its status line and transcript, and give it a conversation without servers.
[assembly: InternalsVisibleTo("Companion.Avatar.Tests")]
[assembly: InternalsVisibleTo("Companion.Avatar.Tests.PlayMode")]
