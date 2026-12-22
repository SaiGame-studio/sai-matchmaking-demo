using System;
using SaiGame.Services;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Commands that must carry the log's next sequence number. Shared by the signed-in player
    /// and the bots: on a conflict it polls the log and tries again with the new number.
    /// </summary>
    public static class MatchCommands
    {
        public delegate void Submit(MatchActionRequest request, Action<MatchActionLogResponse> onSuccess, Action<string> onError);

        private const int MaxAttempts = 6;

        public static void Append(Submit submit, MatchSimulation match, string action, string data, Action<string> done) =>
            Send(submit, match, "append", action, data, done, MaxAttempts);

        public static void Finish(Submit submit, MatchSimulation match, Action<string> done) =>
            Send(submit, match, "finish", "", "", done, MaxAttempts);

        /// <summary>Reads every page after the last replayed action. done gets null on success.</summary>
        public static void Poll(Submit submit, MatchSimulation match, Action<string> done)
        {
            submit(new MatchActionRequest
            {
                match_id = match.MatchId, command = "poll", after = match.LastSeq, request_id = MatchmakingRequestId.New()
            }, page =>
            {
                long before = match.LastSeq;
                match.Apply(page);
                if (page.has_more && match.LastSeq > before) Poll(submit, match, done);
                else done?.Invoke(null);
            }, error => done?.Invoke(error));
        }

        private static void Send(Submit submit, MatchSimulation match, string command, string action, string data,
            Action<string> done, int attempts)
        {
            Poll(submit, match, pollError =>
            {
                if (pollError != null)
                {
                    done?.Invoke(pollError);
                    return;
                }
                submit(new MatchActionRequest
                {
                    match_id = match.MatchId, command = command, action = action, public_data = data,
                    seq = match.NextSeq, request_id = MatchmakingRequestId.New()
                }, _ => Poll(submit, match, __ => done?.Invoke(null)), error =>
                {
                    if (ApiError.IsConflict(error) && attempts > 1 && !match.IsClosed)
                        Send(submit, match, command, action, data, done, attempts - 1);
                    else done?.Invoke(error);
                });
            });
        }
    }
}
