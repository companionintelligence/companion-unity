using System.Threading;
using System.Threading.Tasks;

namespace Companion.Core.Auth
{
    /// <summary>
    /// Something that supplies the bearer token for calls to a service that takes the person's sign-in, such as Companion
    /// Memory with a CI Portal sign-in (<see cref="PortalSignIn"/>). A caller asks for the token before each call, sends it
    /// as <c>Authorization: Bearer</c>, and on a 401 asks for a renewal once and retries once:
    /// <code>
    /// string token = await source.GetAccessTokenAsync(cancel);
    /// reply = await Send(call.WithBearer(token));
    /// if (reply.Status == 401 &amp;&amp; await source.RenewAfterUnauthorizedAsync(token, cancel))
    ///     reply = await Send(call.WithBearer(await source.GetAccessTokenAsync(cancel)));
    /// </code>
    /// Call from the main thread. Never log or show a token.
    /// </summary>
    public interface IBearerTokenSource
    {
        /// <summary>
        /// The token to send, renewed first when it is about to run out; null when there is none to send (signed out, or
        /// it ran out and could not be renewed). Cancelling stops this caller's wait only.
        /// </summary>
        Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// A call sent with <paramref name="refusedToken"/> came back 401: renews the token once (joining a renewal already
        /// under way). True when a newer token is ready, so the call is worth one retry with
        /// <see cref="GetAccessTokenAsync"/>'s token; also true at once when the token was renewed since that call went out.
        /// False when there is no newer token: signed out, or the renewal failed. <paramref name="refusedToken"/> null means
        /// the token kept now.
        /// </summary>
        Task<bool> RenewAfterUnauthorizedAsync(string refusedToken, CancellationToken cancellationToken = default);
    }
}
