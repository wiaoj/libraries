using System.Diagnostics;
using System.Net;
using System.Reflection;

namespace Wiaoj.Resilience.Http.Diagnostics;

internal static class HttpResilienceTracing {
    public const string SourceName = "Wiaoj.Resilience.Http";
    public const string ExecuteActivityName = "http.retry.execute";
    public const string AttemptEventName = "http.retry.attempt";
    public const string SuppressedEventName = "http.retry.suppressed";

    private static readonly string SourceVersion =
        typeof(HttpResilienceTracing).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(HttpResilienceTracing).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly ActivitySource Source = new(SourceName, SourceVersion);

    public static class Tags {
        public const string Pipeline = "resilience.pipeline";
        public const string Key = "resilience.key";
        public const string Outcome = "resilience.outcome";
        public const string MaxAttempts = "resilience.max_retry_attempts";
        public const string Attempts = "resilience.retry_attempts";
        public const string DelayMs = "resilience.retry_delay_ms";
        public const string SuppressionReason = "resilience.suppression_reason";
    }

    public static class Outcomes {
        public const string Success = "success";
        public const string Recovered = "recovered";
        public const string Failure = "failure";
        public const string Cancelled = "cancelled";
    }

    public static Activity? StartExecution(string pipelineName, string key, int maxRetryAttempts) {
        Activity? activity = Source.StartActivity(ExecuteActivityName, ActivityKind.Internal);
        if(activity is null) {
            return null;
        }

        activity.SetTag(Tags.Pipeline, pipelineName);
        activity.SetTag(Tags.Key, key);
        activity.SetTag(Tags.MaxAttempts, maxRetryAttempts);
        return activity;
    }

    public static void RecordAttempt(Activity? activity, HttpRetryAttemptContext context) {
        if(activity is null) {
            return;
        }

        ActivityTagsCollection tags = new() {
            ["resilience.attempt"] = context.AttemptNumber,
            [Tags.DelayMs] = (long)context.Delay.TotalMilliseconds
        };

        if(context.Exception is not null) {
            tags["exception.type"] = context.Exception.GetType().FullName;
            tags["exception.message"] = context.Exception.Message;
        } else if(context.Response is not null) {
            tags["http.response.status_code"] = (int)context.Response.StatusCode;
        }

        activity.AddEvent(new ActivityEvent(AttemptEventName, tags: tags));
    }

    public static void RecordBudgetSuppressed(Activity? activity, bool admissionError) {
        if(activity?.IsAllDataRequested is not true) {
            return;
        }

        // False means only that admission was not confirmed, not necessarily exhaustion.
        activity.AddEvent(new ActivityEvent(SuppressedEventName, tags: new ActivityTagsCollection {
            [Tags.SuppressionReason] = admissionError ? "budget_admission_error" : "budget_not_admitted"
        }));
    }

    public static void MarkSuccess(Activity? activity, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, retryCount > 0 ? Outcomes.Recovered : Outcomes.Success);
        activity.SetStatus(ActivityStatusCode.Ok);
    }

    public static void MarkFailure(Activity? activity, Exception exception, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, Outcomes.Failure);
        activity.AddException(exception);
        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
    }

    public static void MarkHttpFailure(Activity? activity, HttpStatusCode statusCode, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, Outcomes.Failure);
        activity.SetTag("http.response.status_code", (int)statusCode);
        activity.SetStatus(ActivityStatusCode.Error, $"HTTP request failed with status code {(int)statusCode}.");
    }

    public static void MarkCancelled(Activity? activity, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, Outcomes.Cancelled);
    }
}