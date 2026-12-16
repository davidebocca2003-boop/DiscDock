namespace OrbisBatch.Core;

public static class ErrorDetails
{
    public static string Describe(Exception error)
    {
        var details = new List<string>();
        for (Exception? cause = error; cause is not null && details.Count < 8; cause = cause.InnerException)
        {
            var message = $"{cause.GetType().Name}: {cause.Message}";
            details.Add(details.Count == 0 ? message : $"Caused by {message}");
        }
        return string.Join('\n', details);
    }
}
