using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using JCCommon.Clients.LookupCodeServices;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;
using PCSSCommon.Clients.JudicialCalendarServices;
using PCSSCommon.Clients.LookupServices;
using PCSSCommon.Models;
using Scv.Api.Documents.Parsers;
using Scv.Api.Jobs;
using Scv.Api.Services;
using Scv.Core.Infrastructure;
using Scv.Models;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Jobs;

[Collection("ServiceFixture")]
public class AppearanceReasonCacheCollisionTests(
    CourtListServiceFixture courtListFixture,
    FilesServiceFixture filesFixture)
{
    [Theory]
    [InlineData("civil", true)]
    [InlineData("civil", false)]
    [InlineData("criminal", true)]
    [InlineData("criminal", false)]
    public async Task AppearanceReasons_InEitherOrder_CacheEachConsumersValuesAndExpireIndependently(
        string court, bool lookupRunsFirst)
    {
        using var scenario = new AppearanceReasonCacheScenario(courtListFixture, filesFixture, court);
        // Share real storage while isolating the writers' default policies. This case
        // must catch collisions even when the constructor overrides are already fixed.
        var jobCache = scenario.CreateCache();
        var lookupCache = scenario.CreateCache();
        var job = scenario.CreateJob(jobCache);
        var lookup = scenario.CreateLookup(lookupCache);

        // Align relative MemoryCache lifetimes with LazyCache's system-clock deadlines.
        var beforeWrite = scenario.Store.UtcNow = DateTimeOffset.UtcNow;
        ICacheEntry lookupEntry;
        ICacheEntry[] jobEntries;
        if (lookupRunsFirst)
        {
            await scenario.AssertLookupResponse(lookup);
            lookupEntry = Assert.Single(scenario.Store.Writes);
            await job.Execute();
            jobEntries = scenario.Store.Writes.Skip(1).ToArray();
        }
        else
        {
            await job.Execute();
            jobEntries = scenario.Store.Writes.ToArray();
            await scenario.AssertLookupResponse(lookup);
            lookupEntry = Assert.Single(scenario.Store.Writes.Skip(jobEntries.Length));
        }

        // Revisit the first consumer before the second so an eviction is observable as a refetch.
        if (lookupRunsFirst)
        {
            await scenario.AssertLookupResponse(lookup);
            await job.Execute();
        }
        else
        {
            await job.Execute();
            await scenario.AssertLookupResponse(lookup);
        }

        scenario.VerifyLookupFetches(Times.Once());
        scenario.VerifyJobFetches(Times.Once());
        scenario.VerifyScheduledCaseQueries(Times.Exactly(4));
        Assert.Equal(jobEntries.Length + 1, scenario.Store.Writes.Count);

        var lookupValues = await lookupCache.GetAsync<ICollection<LookupCode>>((string)lookupEntry.Key);
        Assert.Equal(AppearanceReasonCacheScenario.LookupReasonCode, Assert.Single(lookupValues).Code);
        scenario.Store.AssertAbsoluteLifetime(lookupEntry, AppearanceReasonCacheScenario.LookupLifetime, beforeWrite);

        var jobValues = new List<AppearanceReason>();
        foreach (var entry in jobEntries)
        {
            jobValues.AddRange(await jobCache.GetAsync<ICollection<AppearanceReason>>((string)entry.Key));
            scenario.Store.AssertAbsoluteLifetime(entry, AppearanceReasonCacheScenario.ApplicationLifetime, beforeWrite);
        }
        Assert.Equal(new[] { "PCSS-CIVIL", "PCSS-CRIMINAL" }, jobValues.Select(reason => reason.Code).OrderBy(code => code));

        scenario.Store.UtcNow = jobEntries.Max(entry => entry.AbsoluteExpiration.Value);
        Assert.All(jobEntries, entry => Assert.False(scenario.Store.TryGetValue(entry.Key, out _)));
        await scenario.AssertLookupResponse(lookup);
        scenario.VerifyLookupFetches(Times.Once());

        scenario.Store.UtcNow = lookupEntry.AbsoluteExpiration.Value;
        Assert.False(scenario.Store.TryGetValue(lookupEntry.Key, out _));
    }
}

[Collection("ServiceFixture")]
public class AppearanceReasonCacheExpirationTests(
    CourtListServiceFixture courtListFixture,
    FilesServiceFixture filesFixture)
{
    [Theory]
    [InlineData("civil")]
    [InlineData("criminal")]
    public async Task LookupAppearanceReasons_UseConfiguredLookupDuration(string court)
    {
        using var scenario = new AppearanceReasonCacheScenario(courtListFixture, filesFixture, court);
        var lookup = scenario.CreateLookup(scenario.CreateCache());

        var beforeWrite = DateTimeOffset.UtcNow;
        await scenario.AssertLookupResponse(lookup);

        var entry = Assert.Single(scenario.Store.Writes);
        scenario.Store.AssertAbsoluteLifetime(entry, AppearanceReasonCacheScenario.LookupLifetime, beforeWrite);
        scenario.Store.UtcNow = entry.AbsoluteExpiration.Value.AddTicks(-1);
        await scenario.AssertLookupResponse(lookup);
        scenario.VerifyLookupFetches(Times.Once());
        scenario.Store.UtcNow = entry.AbsoluteExpiration.Value;
        Assert.False(scenario.Store.TryGetValue(entry.Key, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JobAppearanceReasons_UseApplicationDefaultDuration(bool constructLookup)
    {
        using var scenario = new AppearanceReasonCacheScenario(courtListFixture, filesFixture, "civil");
        var cache = scenario.CreateCache();
        var job = scenario.CreateJob(cache);
        if (constructLookup)
        {
            // No lookup read in this test. The shared default is the only possible source of interference.
            _ = scenario.CreateLookup(cache);
        }

        var beforeWrite = DateTimeOffset.UtcNow;
        await job.Execute();

        var entries = scenario.Store.Writes.ToArray();
        Assert.NotEmpty(entries);
        Assert.All(entries, entry => scenario.Store.AssertAbsoluteLifetime(
            entry, AppearanceReasonCacheScenario.ApplicationLifetime, beforeWrite));
        scenario.Store.UtcNow = entries.Min(entry => entry.AbsoluteExpiration.Value).AddTicks(-1);
        await job.Execute();
        scenario.VerifyJobFetches(Times.Once());
        scenario.VerifyScheduledCaseQueries(Times.Exactly(4));
        scenario.Store.UtcNow = entries.Max(entry => entry.AbsoluteExpiration.Value);
        Assert.All(entries, entry => Assert.False(scenario.Store.TryGetValue(entry.Key, out _)));
    }
}

internal sealed class AppearanceReasonCacheScenario : IDisposable
{
    private const int LookupDurationMinutes = 45;
    public static readonly TimeSpan ApplicationLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LookupLifetime = TimeSpan.FromMinutes(LookupDurationMinutes);
    public const string LookupReasonCode = "JC-ONLY";
    private const string LookupReasonDescription = "JC appearance reason";
    private const string JobReasonCodes = "PCSS-CIVIL,PCSS-CRIMINAL";

    private readonly CourtListServiceFixture _courtListFixture;
    private readonly FilesServiceFixture _filesFixture;
    private readonly string _court;
    private readonly Mock<HttpMessageHandler> _handler = new(MockBehavior.Strict);
    private readonly HttpClient _httpClient;
    private readonly Mock<JudicialCalendarServicesClient> _calendar;
    private readonly Mock<LookupServicesClient> _pcssLookup;
    private readonly IConfiguration _configuration = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string>
        {
            ["Caching:LookupExpiryMinutes"] = LookupDurationMinutes.ToString(),
            ["AZURE:SERVICE_ACCOUNT"] = "test@example.test",
            ["RESERVED_JUDGEMENTS:SUBJECT"] = "Reserved judgments",
            ["RESERVED_JUDGEMENTS:ATTACHMENT_NAME"] = "judgments.csv",
            ["RESERVED_JUDGEMENTS:SENDER"] = "sender@example.test"
        }).Build();

    public AppearanceReasonCacheScenario(CourtListServiceFixture courtListFixture, FilesServiceFixture filesFixture, string court)
    {
        _courtListFixture = courtListFixture;
        _filesFixture = filesFixture;
        _court = court;
        _handler.Protected().Setup("Dispose", ItExpr.Is<bool>(disposing => disposing)).CallBase();
        _httpClient = new HttpClient(_handler.Object) { BaseAddress = new Uri("https://lookup.example.test/") };
        _handler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri.AbsolutePath == $"/codes/{court}/appearance/reasons"),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    [{"codeType":"APPR","code":"{{LookupReasonCode}}","shortDesc":"{{LookupReasonDescription}}","longDesc":"","flex":""}]
                    """, System.Text.Encoding.UTF8, "application/json")
            });

        _calendar = new Mock<JudicialCalendarServicesClient>(MockBehavior.Strict, _httpClient);
        _calendar.Setup(client => client.GetUpcomingSeizedAssignedCasesAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync([]);
        _pcssLookup = new Mock<LookupServicesClient>(MockBehavior.Strict, _httpClient);
        _pcssLookup.Setup(client => client.GetAppearanceReasonsCivilAsync())
            .ReturnsAsync([new AppearanceReason { Code = "PCSS-CIVIL" }]);
        _pcssLookup.Setup(client => client.GetAppearanceReasonsCriminalAsync())
            .ReturnsAsync([new AppearanceReason { Code = "PCSS-CRIMINAL" }]);
        _pcssLookup.Setup(client => client.GetAppearanceReasonsFamilyAsync()).ReturnsAsync([]);
        _pcssLookup.Setup(client => client.GetAppearanceReasonsJustinAsync()).ReturnsAsync([]);
        _pcssLookup.Setup(client => client.GetAppearanceReasonsCeisAsync()).ReturnsAsync([]);
    }

    public CacheTestStore Store { get; } = new();
    public IAppCache CreateCache() => Store.CreateCache((int)ApplicationLifetime.TotalSeconds);

    public LookupService CreateLookup(IAppCache cache) =>
        new(_configuration, new LookupCodeServicesClient(_httpClient), cache, dcService: null);

    public SyncAssignedCasesJob CreateJob(IAppCache cache)
    {
        var email = new Mock<IEmailService>(MockBehavior.Strict);
        email.Setup(service => service.GetFilteredEmailsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([]);
        var cases = new Mock<ICaseService>(MockBehavior.Strict);
        cases.Setup(service => service.ReplaceAllAssignedCasesAsync(It.IsAny<List<CaseDto>>()))
            .ReturnsAsync(OperationResult.Success());
        return new SyncAssignedCasesJob(
            _configuration, cache, new Mapper(), NullLogger<SyncAssignedCasesJob>.Instance,
            email.Object, Mock.Of<ICsvParser>(), Mock.Of<IJudgeService>(), cases.Object,
            _courtListFixture.MockCourtListService.Object, _calendar.Object, _pcssLookup.Object,
            _filesFixture.MockFilesService.Object);
    }

    public async Task AssertLookupResponse(LookupService lookup)
    {
        var description = _court == "civil"
            ? await lookup.GetCivilAppearanceReasonsDescription(LookupReasonCode)
            : await lookup.GetCriminalAppearanceReasonsDescription(LookupReasonCode);
        Assert.Equal(LookupReasonDescription, description);
    }

    public void VerifyLookupFetches(Times times) =>
        _handler.Protected().Verify("SendAsync", times, ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());

    public void VerifyJobFetches(Times times)
    {
        _pcssLookup.Verify(client => client.GetAppearanceReasonsCivilAsync(), times);
        _pcssLookup.Verify(client => client.GetAppearanceReasonsCriminalAsync(), times);
    }

    public void VerifyScheduledCaseQueries(Times times) =>
        _calendar.Verify(client => client.GetUpcomingSeizedAssignedCasesAsync(JobReasonCodes, It.IsAny<string>()), times);

    public void Dispose()
    {
        Store.Dispose();
        _httpClient.Dispose();
    }
}
