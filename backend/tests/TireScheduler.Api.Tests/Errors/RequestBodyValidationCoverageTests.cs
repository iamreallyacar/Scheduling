using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TireScheduler.Api.Security;

namespace TireScheduler.Api.Tests.Errors;

// Every documented API endpoint that accepts a request body must reject malformed JSON with 400
// rather than failing with a 500 or silently ignoring it.
public sealed partial class RequestBodyValidationCoverageTests(SchedulerApiFixture api) : IClassFixture<SchedulerApiFixture>
{
    [Fact]
    public async Task AC_163_every_endpoint_that_reads_a_body_rejects_malformed_json_with_400()
    {
        string openApiJson = await File.ReadAllTextAsync(OpenApiPath(), TestContext.Current.CancellationToken);
        using JsonDocument doc = JsonDocument.Parse(openApiJson);
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);

        List<(string Method, string Path)> bodyEndpoints = [];
        foreach (JsonProperty pathEntry in doc.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (JsonProperty op in pathEntry.Value.EnumerateObject())
            {
                if (op.Value.TryGetProperty("requestBody", out _))
                {
                    bodyEndpoints.Add((op.Name.ToUpperInvariant(), pathEntry.Name));
                }
            }
        }

        Assert.NotEmpty(bodyEndpoints);

        foreach ((string method, string template) in bodyEndpoints)
        {
            string resolvedPath = ParameterPlaceholder().Replace(template, "1");
            // Demo endpoints require demo mode to be enabled; skip when demo mode is disabled in this fixture.
            if (resolvedPath.StartsWith("/api/v1/demo/", StringComparison.Ordinal))
            {
                continue;
            }

            using StringContent malformed = new("{not-valid-json", Encoding.UTF8, "application/json");
            HttpResponseMessage response = await admin.SendAsync(new HttpMethod(method), resolvedPath, body: malformed);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    private static string OpenApiPath([CallerFilePath] string thisFilePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFilePath)!, "..", "..", "..", "openapi", "tire-scheduler-v1.json"));

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex ParameterPlaceholder();
}
