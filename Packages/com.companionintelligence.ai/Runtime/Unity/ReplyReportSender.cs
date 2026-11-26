using System.Threading;
using System.Threading.Tasks;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// Sends a report the user confirmed (<see cref="ReplyReporting"/>): opens the email app with the report filled in, or
    /// posts its JSON to the https endpoint the policy allowed. Returns what to tell the user. Nothing is sent without the
    /// user's second press; the settings model calls this only then.
    /// </summary>
    public static class ReplyReportSender
    {
        public static string Send(ReplyReport report, IHttpTransport transport = null)
        {
            if (report == null) return "There is nothing to report.";
            switch (report.Channel)
            {
                case ReplyReportChannel.Email:
                    Application.OpenURL(report.MailtoUri);
                    return "Your email app opens with the report to " + report.Recipient + ". Send it from there.";

                case ReplyReportChannel.Https:
                    _ = PostAsync(report, transport ?? AiRuntime.Transport);
                    return "Sending the report to " + report.Recipient + "...";

                default:
                    return "The report could not be sent: " + report.Error;
            }
        }

        private static async Task PostAsync(ReplyReport report, IHttpTransport transport)
        {
            var reply = await AiHttp.SendAsync(transport, AiHttp.PostJson(report.CheckedUrl, report.Json, 15f), CancellationToken.None)
                .ConfigureAwait(false);
            UserNotices.Post(reply.IsSuccess
                ? "Report sent to " + report.Recipient + ". Thank you."
                : "The report could not be sent (" + AiHttp.Describe(reply) + ").");
        }
    }
}
