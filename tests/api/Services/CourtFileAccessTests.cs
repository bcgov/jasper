using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Scv.Api.Services.Files;
using Scv.Core.ContractResolver;
using Scv.Core.Exceptions;
using Xunit;

namespace tests.api.Services;

public class CourtFileAccessTests
{
    [Theory]
    [InlineData(CourtLevelCd.P, true)]
    [InlineData(CourtLevelCd.S, false)]
    [InlineData(CourtLevelCd.A, false)]
    [InlineData(null, true)]
    public void IsAllowed_AllowsOnlyProvincialAndOmittedCourtLevels(CourtLevelCd? courtLevel, bool expected)
    {
        Assert.Equal(expected, CourtFileAccess.IsAllowed(courtLevel));
    }

    [Theory]
    [InlineData("P", CourtLevelCd.P)]
    [InlineData("S", CourtLevelCd.S)]
    [InlineData("A", CourtLevelCd.A)]
    [InlineData("s", CourtLevelCd.S)]
    [InlineData(" a ", CourtLevelCd.A)]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("X", null)]
    public void ToCourtLevel_FromString_MapsKnownValuesAndTreatsOthersAsOmitted(string value, CourtLevelCd? expected)
    {
        Assert.Equal(expected, CourtFileAccess.ToCourtLevel(value));
    }

    [Theory]
    [InlineData(CivilFileDetailResponseCourtLevelCd.P, CourtLevelCd.P)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.S, CourtLevelCd.S)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.A, CourtLevelCd.A)]
    [InlineData((CivilFileDetailResponseCourtLevelCd)99, null)]
    public void ToCourtLevel_FromCivilDetail_MapsByName(CivilFileDetailResponseCourtLevelCd value, CourtLevelCd? expected)
    {
        Assert.Equal(expected, CourtFileAccess.ToCourtLevel(value));
    }

    [Theory]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.P, CourtLevelCd.P)]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.S, CourtLevelCd.S)]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.A, CourtLevelCd.A)]
    [InlineData((CriminalFileDetailResponseCourtLevelCd)99, null)]
    public void ToCourtLevel_FromCriminalDetail_MapsByName(CriminalFileDetailResponseCourtLevelCd value, CourtLevelCd? expected)
    {
        Assert.Equal(expected, CourtFileAccess.ToCourtLevel(value));
    }

    [Fact]
    public void OmittedCourtLevel_DeserializesToProvincial_AndIsAllowed()
    {
        var settings = new JsonSerializerSettings
        {
            ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() }
        };
        var detail = JsonConvert.DeserializeObject<CivilFileDetailResponse>("{\"physicalFileId\":\"1\"}", settings);

        Assert.Equal("1", detail.PhysicalFileId);
        Assert.Equal(CivilFileDetailResponseCourtLevelCd.P, detail.CourtLevelCd);
        Assert.True(CourtFileAccess.IsAllowed(CourtFileAccess.ToCourtLevel(detail.CourtLevelCd)));
    }

    [Theory]
    [InlineData(CourtLevelCd.S)]
    [InlineData(CourtLevelCd.A)]
    public async Task GetAuthorizedAsync_ThrowsNotAuthorized_WhenProhibited(CourtLevelCd courtLevel)
    {
        var ex = await Assert.ThrowsAnyAsync<NotAuthorizedException>(() =>
            CourtFileAccess.GetAuthorizedAsync(() => Task.FromResult(new object()), _ => courtLevel));

        Assert.Equal(CourtFileAccess.DeniedMessage, ex.Message);
    }

    [Fact]
    public async Task GetAuthorizedAsync_ReturnsResult_WhenAllowed()
    {
        var expected = new object();
        var retrieveCount = 0;

        var result = await CourtFileAccess.GetAuthorizedAsync(
            () => { retrieveCount++; return Task.FromResult(expected); },
            _ => CourtLevelCd.P);

        Assert.Same(expected, result);
        Assert.Equal(1, retrieveCount);
    }

    [Fact]
    public async Task GetAuthorizedAsync_ReturnsNull_WithoutEvaluatingCourtLevel()
    {
        var result = await CourtFileAccess.GetAuthorizedAsync<object>(
            () => Task.FromResult<object>(null),
            _ => throw new InvalidOperationException("Court level should not be evaluated."));

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAuthorizedAsync_PropagatesRetrievalExceptions()
    {
        await Assert.ThrowsAsync<ApiException>(() =>
            CourtFileAccess.GetAuthorizedAsync<object>(
                () => throw new ApiException("Not Found", 404, null, null, null),
                _ => CourtLevelCd.P));
    }

    [Fact]
    public void ExcludeProhibitedFiles_RemovesSupremeAndAppealRows_AndPreservesMetadata()
    {
        var response = new FileSearchResponse
        {
            ResponseCd = "0",
            ResponseMessageTxt = "message",
            RecCount = "3",
            FileDetail = new List<FileDetail>
            {
                new() { PhysicalFileId = "p", CourtLevelCd = CourtLevelCd.P },
                new() { PhysicalFileId = "s", CourtLevelCd = CourtLevelCd.S },
                new() { PhysicalFileId = "a", CourtLevelCd = CourtLevelCd.A },
            }
        };

        var result = CourtFileAccess.ExcludeProhibitedFiles(response);

        Assert.Equal("p", Assert.Single(result.FileDetail).PhysicalFileId);
        Assert.Equal("3", result.RecCount);
        Assert.Equal("0", result.ResponseCd);
        Assert.Equal("message", result.ResponseMessageTxt);
    }

    [Fact]
    public void ExcludeProhibitedFiles_HandlesMissingResponseOrRows()
    {
        Assert.Null(CourtFileAccess.ExcludeProhibitedFiles(null));

        var response = new FileSearchResponse { FileDetail = null };
        Assert.Null(CourtFileAccess.ExcludeProhibitedFiles(response).FileDetail);
    }
}
