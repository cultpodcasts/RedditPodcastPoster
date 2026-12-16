using System.Text;
using System.Text.Json;
using Azure.Core.Serialization;
using FluentAssertions;
using Api.Dtos.Extensions;
using Api.Models;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Models;

/// <summary>Only the <c>X-Submit-Staging: 1</c> header requests staging (#1813); the body never does.</summary>
public class SubmitStagingHeaderTests
{
    private static readonly JsonObjectSerializer IsolatedSerializer = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    });

    [Fact(DisplayName =
        "The header X-Submit-Staging with the value 1 requests staging, whatever the header name's casing.")]
    public void the_value_one_requests_staging()
    {
        // Arrange
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        req.Object.Headers.Add("x-submit-staging", "1");

        // Act
        var requested = SubmitStagingHeader.IsRequested(req.Object);

        // Assert
        requested.Should().BeTrue();
    }

    [Theory(DisplayName =
        "Any other header value (0, true, blank) and an absent header leave staging off.")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("yes")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("11")]
    public void any_other_value_is_off(string value)
    {
        // Arrange
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        req.Object.Headers.Add(SubmitStagingHeader.Name, value);

        // Act
        var requested = SubmitStagingHeader.IsRequested(req.Object);

        // Assert
        requested.Should().BeFalse();
    }

    [Fact(DisplayName = "An absent header leaves staging off.")]
    public void an_absent_header_is_off()
    {
        // Arrange
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var requested = SubmitStagingHeader.IsRequested(req.Object);

        // Assert
        requested.Should().BeFalse();
    }

    [Theory(DisplayName =
        "A body field cannot request staging or choose the submitter: stageRequested, staged and stagingSubmitter in the JSON never reach the domain request.")]
    [InlineData("stageRequested")]
    [InlineData("StageRequested")]
    [InlineData("staged")]
    [InlineData("stage")]
    public async Task a_body_field_cannot_request_staging(string field)
    {
        // Arrange
        var json = $$"""{ "url": "https://open.spotify.com/episode/abc", "{{field}}": true, "stagingSubmitter": { "subject": "x", "permission": "curate" } }""";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var bound = (global::Api.Dtos.SubmitUrlRequest)(await IsolatedSerializer.DeserializeAsync(
            stream, typeof(global::Api.Dtos.SubmitUrlRequest), CancellationToken.None))!;

        // Act
        var model = bound.ToModel();

        // Assert
        model.StageRequested.Should().BeFalse();
        model.StagingSubmitter.Should().BeNull();
    }
}
