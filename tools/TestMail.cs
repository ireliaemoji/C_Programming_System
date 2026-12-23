using System.Text.Json;
using System.Text.RegularExpressions;

// Only compiled into the temporary API copy in test-pilot-deployment.py.
internal sealed class TestMail : HttpMessageHandler
{
    private static int attempts;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        const string file = "attempts.txt";
        switch (Interlocked.Increment(ref attempts))
        {
            case 1:
                File.AppendAllLines(file, ["rejected"]);
                return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
            case 2:
                File.AppendAllLines(file, ["timeout"]);
                await Task.Delay(Timeout.Infinite, ct);
                break;
        }
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        var code = Regex.Match(body.GetProperty("text").GetString()!, "[0-9]{6}").Value;
        if (code.Length != 6) throw new InvalidDataException();
        File.AppendAllLines(file, [code]);
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }
}
