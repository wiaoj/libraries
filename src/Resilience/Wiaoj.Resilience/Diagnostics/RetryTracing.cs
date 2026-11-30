using System.Diagnostics;
using System.Reflection;

namespace Wiaoj.Resilience.Diagnostics;

internal static class RetryTracing {
    public const string SourceName = "Wiaoj.Resilience.Retry";
    public const string ExecuteActivityName = "retry.execute";
    public const string AttemptEventName = "retry.attempt";

    private static readonly string SourceVersion =
        typeof(RetryTracing).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RetryTracing).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly ActivitySource Source = new(SourceName, SourceVersion);

    public static class Tags {
        public const string Key = "resilience.key";
        public const string Outcome = "resilience.outcome";
        public const string MaxAttempts = "resilience.max_retry_attempts";
        public const string Attempts = "resilience.retry_attempts";
        public const string DelayMs = "resilience.retry_delay_ms";
    }

    public static class Outcomes {
        public const string Success = "success";
        public const string Recovered = "recovered";
        public const string Failure = "failure";
        public const string Cancelled = "cancelled";
    }

    public static Activity? StartExecution(string key, int maxRetryAttempts) {
        Activity? activity = Source.StartActivity(ExecuteActivityName, ActivityKind.Internal);
        if(activity is null) {
            return null;
        }

        activity.SetTag(Tags.Key, key);
        activity.SetTag(Tags.MaxAttempts, maxRetryAttempts);
        return activity;
    }

    public static void RecordAttempt(Activity? activity, RetryAttemptContext context) {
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
        } else {
            tags["resilience.retry_reason"] = "result";
        }

        activity.AddEvent(new ActivityEvent(AttemptEventName, tags: tags));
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

    public static void MarkResultFailure(Activity? activity, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, Outcomes.Failure);
        activity.SetStatus(ActivityStatusCode.Error, "Operation returned a retryable result after exhausting retries.");
    }

    public static void MarkCancelled(Activity? activity, int retryCount) {
        if(activity is null) {
            return;
        }

        activity.SetTag(Tags.Attempts, retryCount);
        activity.SetTag(Tags.Outcome, Outcomes.Cancelled);
    }
}