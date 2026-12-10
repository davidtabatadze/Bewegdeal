using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace Bewegdeal.Tools
{
    public static class RequestLimitTool
    {
        public const string Message = "Bewegdeal ist gerade stark ausgelastet. Bitte versuchen Sie es in ein paar Sekunden erneut.";

        private static long _rejected;
        private static long _lastLog;

        public static void Configure(RateLimiterOptions options, IConfiguration configuration)
        {
            var permitLimit = configuration.GetValue("RateLimit:PermitLimit", 32);
            var queueLimit = configuration.GetValue("RateLimit:QueueLimit", 100);

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetConcurrencyLimiter("bewegdeal", key => new ConcurrencyLimiterOptions
                {
                    PermitLimit = permitLimit,
                    QueueLimit = queueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                })
            );
            options.RejectionStatusCode = StatusCodes.Status503ServiceUnavailable;
            options.OnRejected = OnRejected;
        }

        private static async ValueTask OnRejected(OnRejectedContext context, CancellationToken token)
        {
            var rejected = Interlocked.Increment(ref _rejected);
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastLog);

            if ((last == 0 || now - last >= 60000) && Interlocked.CompareExchange(ref _lastLog, now, last) == last)
            {
                context.HttpContext.RequestServices
                       .GetRequiredService<ILoggerFactory>()
                       .CreateLogger(nameof(RequestLimitTool))
                       .LogWarning("Request limit reached: {Rejected} requests rejected since start", rejected);
            }

            var response = context.HttpContext.Response;
            response.Headers.RetryAfter = "5";
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteAsync(Message, token);
        }
    }
}
