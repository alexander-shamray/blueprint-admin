using System.Globalization;
using System.Net.ServerSentEvents;
using System.Text.Json.Nodes;
using Admin.Host.Assistant;
using Admin.Host.Compose;
using Admin.Host.Security;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Admin.Host.Jobs;

public static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobs(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/jobs", (JobRegistry registry) => TypedResults.Ok(registry.All().Select(JobSummary.Of).ToList()));

        app.MapGet("/api/jobs/{id}", Results<Ok<JobView>, ProblemHttpResult> (string id, JobRegistry registry) =>
            registry.Find(id) is Job job
                ? TypedResults.Ok(new JobView(JobSummary.Of(job), [.. job.Tail(200).Select(ComposeJsonLine.Plain)]))
                : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such job", detail: id));

        app.MapGet(
            PhoneAccess.JobStreamRoute,
            IResult (
                string id,
                long? after,
                HttpContext context,
                JobRegistry registry,
                IHostApplicationLifetime lifetime,
                PhoneAccess phone,
                AdminRedactor redactor,
                CancellationToken cancellationToken) =>
            {
                if (registry.Find(id) is not Job job)
                {
                    return TypedResults.Problem(
                        statusCode: StatusCodes.Status404NotFound,
                        title: "No such job",
                        detail: id);
                }

                // The header wins: EventSource reconnects to the URL it was opened with, so
                // an explicit ?after is stale once the browser has sent Last-Event-ID (spec §5.10).
                long resumeAfter = ParseLastEventId(context) ?? after ?? -1;

                return TypedResults.ServerSentEvents(StoppingStream.Until(
                    token => phone.Covers(context.Request)
                        ? JobStream.Events(job, resumeAfter, token).Select(Redacted)
                        : JobStream.Events(job, resumeAfter, token),
                    lifetime.ApplicationStopping,
                    cancellationToken));

                // Written again first, as an event spells a quote \u0022, which no rule of the redactor reads as one.
                SseItem<string> Redacted(SseItem<string> item) =>
                    new(redactor.Redact(JsonNode.Parse(item.Data)!.ToJsonString(AdminReadTools.Json)), item.EventType)
                    {
                        EventId = item.EventId,
                    };
            });

        return app;
    }

    private static long? ParseLastEventId(HttpContext context)
    {
        string? header = context.Request.Headers["Last-Event-ID"].FirstOrDefault();

        return long.TryParse(header, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : null;
    }
}

public sealed record JobView(JobSummary Summary, IReadOnlyList<OutputLine> Lines);
