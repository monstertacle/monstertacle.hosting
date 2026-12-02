namespace Monstertacle.Hosting.Tests;

internal sealed class LoseResponse(HttpMessageHandler inner, string pathSuffix) : DelegatingHandler(inner)
{
    private int dropped;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var response = await base.SendAsync(request, token);
        if (response.IsSuccessStatusCode &&
            request.RequestUri?.AbsolutePath.EndsWith(pathSuffix, StringComparison.Ordinal) == true &&
            Interlocked.Exchange(ref dropped, 1) == 0)
        {
            response.Dispose();
            throw new HttpRequestException("Fixture dropped a successful response.");
        }

        return response;
    }
}
