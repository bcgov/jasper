using System;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Amazon;
using Amazon.Lambda;
using Azure.Identity;
using DARSCommon.Handlers;
using GdPicture14;
using Hangfire;
using Hangfire.Common;
using Hangfire.PostgreSql;
using JCCommon.Clients.FileServices;
using JCCommon.Clients.LocationServices;
using JCCommon.Clients.LookupCodeServices;
using JCCommon.Clients.UserService;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using MongoDB.Driver;
using nClam;
using PostgreSQL.ListenNotify.DependencyInjection;
using Scv.Api.Documents;
using Scv.Api.Documents.Conversion;
using Scv.Api.Documents.Extractors;
using Scv.Api.Documents.Parsers;
using Scv.Api.Documents.Strategies;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Encryption;
using Scv.Api.Infrastructure.Hangfire;
using Scv.Api.Infrastructure.HealthChecks;
using Scv.Api.Infrastructure.Options;
using Scv.Api.Jobs;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Api.SignalR;
using Scv.Api.SignalR.Notifications;
using Scv.Core.Exceptions;
using Scv.Core.Handler;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Cso.Infrastructure.Options;
using Scv.Db.Contexts;
using Scv.Db.Interceptors;
using Scv.Db.Repositories;
using Scv.Db.Seeders;
using Scv.Models.AccessControlManagement;
using BasicAuthenticationHeaderValue = JCCommon.Framework.BasicAuthenticationHeaderValue;
using CSOJudicialServices = CSOCommon.Clients.JudicialServices;
using LogNotesServices = DARSCommon.Clients.LogNotesServices;
using PCSSActivityServices = PCSSCommon.Clients.ActivityServices;
using PCSSAuthorizationServices = PCSSCommon.Clients.AuthorizationServices;
using PCSSConfigServices = PCSSCommon.Clients.ConfigurationServices;
using PCSSCourtCalendarServices = PCSSCommon.Clients.CourtCalendarServices;
using PCSSFileDetailServices = PCSSCommon.Clients.FileDetailServices;
using PCSSGlobalNonSittingDaysServices = PCSSCommon.Clients.GlobalNonSittingDaysServicesClient;
using PCSSJudicialCalendarServices = PCSSCommon.Clients.JudicialCalendarServices;
using PCSSLocationServices = PCSSCommon.Clients.LocationServices;
using PCSSLookupServices = PCSSCommon.Clients.LookupServices;
using PCSSPersonServices = PCSSCommon.Clients.PersonServices;
using PCSSReportServices = PCSSCommon.Clients.ReportServices;
using PCSSSearchDateServices = PCSSCommon.Clients.SearchDateServices;
using PCSSTimebankServices = PCSSCommon.Clients.TimebankServices;
using TdDocumentsServices = TDCommon.Clients.DocumentsServices;
using TranscriptsServices = DARSCommon.Clients.TranscriptsServices;

namespace Scv.Api.Infrastructure
{
    public static class ServiceCollectionExtensions
    {
        const string X_APIGW_KEY_HEADER = "x-api-key";
        const string X_ORIGIN_VERIFY_HEADER = "x-origin-verify";
        const string X_TARGET_APP = "x-target-app";

        public static void AddNutrient(this IServiceCollection services, IConfiguration configuration)
        {
            LicenseManager licenseManager = new();
            licenseManager.RegisterKEY(configuration.GetValue<string>("NUTRIENT_BE_LICENSE_KEY"));

            services.AddScoped<IDocumentMerger, DocumentMerger>();
            services.AddScoped<IPdfPageEditor, PdfPageEditor>();
            services.AddScoped<IDocumentRetriever, DocumentRetriever>();
            services.AddScoped<IDocumentConverter, DocumentConverter>();
            services.AddSingleton<DocumentConversionConcurrencyLimiter>();
            services.AddSingleton<IDocumentPdfFallbackPolicy, DocumentPdfFallbackPolicy>();
            services.AddSingleton<IValidateOptions<DocumentConversionOptions>, DocumentConversionOptionsValidator>();
            services.AddSingleton<IDocumentConversionSecurityPreflight, DocumentConversionSecurityPreflight>();
            services.AddSingleton<IDocumentProcessRunner, DocumentProcessRunner>();
            services.AddSingleton<LibreOfficeConversionConcurrencyLimiter>();
            services.AddSingleton<IDocumentPdfConversionStrategy, OfficeImoPdfConversionStrategy>();
            services.AddSingleton<IDocumentPdfConversionStrategy, LibreOfficePdfConversionStrategy>();
            services.AddSingleton<IDocumentPdfConversionStrategy, MagickDocumentPdfConversionStrategy>();
            services.AddSingleton<DocumentPdfRouteTable>();
            services.AddSingleton<IDocumentPdfRouteTable>(provider => provider.GetRequiredService<DocumentPdfRouteTable>());
            services.AddHostedService(provider => provider.GetRequiredService<DocumentPdfRouteTable>());
            services.AddSingleton<DocumentPdfConversionPipeline>();
            services.AddScoped<IDocumentPdfConversionService, DocumentPdfConversionService>();
            services.AddScoped<IPdfMergePreparationStrategyResolver, PdfMergePreparationStrategyResolver>();
            services.AddScoped<IPdfMergePreparationStrategy, TransitoryDocumentPdfMergePreparationStrategy>();
            services.AddScoped<IPdfMergePreparationStrategy, DefaultPdfMergePreparationStrategy>();
            // Resolve the file service only when a file or court report strategy runs.
            services.AddScoped<IDocumentStrategy>(provider => new FileStrategy(() => provider.GetRequiredService<FilesService>()));
            services.AddScoped<IDocumentStrategy, ROPStrategy>();
            services.AddScoped<IDocumentStrategy, ReportStrategy>();
            services.AddScoped<IDocumentStrategy>(provider => new CourtSummaryReportStrategy(() => provider.GetRequiredService<FilesService>()));
            services.AddScoped<IDocumentStrategy>(provider => new TranscriptStrategy(
                provider.GetRequiredService<TranscriptsServices.TranscriptsServicesClient>(),
                provider.GetRequiredService<ILogger<TranscriptStrategy>>(),
                () => provider.GetRequiredService<DarsService>()));
            services.AddScoped<IDocumentStrategy, TransitoryDocumentStrategy>();
            services.AddScoped<IDocumentStrategy, OrderDocumentStrategy>();

            services.AddScoped<IDeskOrderDetailsExtractor, DeskOrderDetailsExtractor>();
            services.AddScoped<ICsoTextSanitizer, CsoTextSanitizer>();
        }

        public static IServiceCollection AddMapster(this IServiceCollection services, Action<TypeAdapterConfig> options = null)
        {
            var config = TypeAdapterConfig.GlobalSettings;
            config.Scan(Assembly.GetAssembly(typeof(Startup)) ?? throw new InvalidOperationException());

            options?.Invoke(config);

            services.AddSingleton(config);
            services.AddScoped<IMapper>(sp => new Mapper(sp.GetRequiredService<TypeAdapterConfig>()));

            return services;
        }

        public static IServiceCollection AddJasperDb(this IServiceCollection services, IConfiguration configuration)
        {
            var connectionString = configuration.GetValue<string>("MONGODB_CONNECTION_STRING");
            var dbName = configuration.GetValue<string>("MONGODB_NAME");
            var mongoTlsPem = configuration.GetValue<string>("MONGODB_TLS_PEM");
            var useMongoTlsPem = configuration.GetValue<bool>("MONGODB_USE_TLS_PEM");
            var maxIdleTimeSeconds = configuration.GetValue<int?>("MONGODB_MAX_IDLE_TIME_SECONDS");

            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(dbName))
            {
                return services;
            }

            services.AddSingleton<IMongoClient>(m =>
            {
                var logger = m.GetRequiredService<ILogger<MongoClient>>();
                var settings = MongoClientSettings.FromConnectionString(connectionString);

                if (maxIdleTimeSeconds is int idleTimeSeconds)
                {
                    settings.MaxConnectionIdleTime = TimeSpan.FromSeconds(idleTimeSeconds);
                    logger.LogInformation("MongoDB maximum connection idle time set to {MaxConnectionIdleTimeSeconds} seconds.", idleTimeSeconds);
                }

                if (useMongoTlsPem && !string.IsNullOrWhiteSpace(mongoTlsPem))
                {
                    var pemValue = mongoTlsPem;

                    try
                    {
                        using var jsonDoc = JsonDocument.Parse(mongoTlsPem);
                        if (jsonDoc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            if (jsonDoc.RootElement.TryGetProperty("pem", out var pemProperty))
                            {
                                pemValue = pemProperty.GetString();
                            }
                            else if (jsonDoc.RootElement.TryGetProperty("ca", out var caProperty))
                            {
                                pemValue = caProperty.GetString();
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        // Secret is not JSON. Treat it as raw PEM text.
                    }

                    var normalizedPem = pemValue?.Replace("\\n", "\n").Trim();
                    if (string.IsNullOrWhiteSpace(normalizedPem))
                    {
                        throw new ConfigurationException("MONGODB_TLS_PEM is set but does not contain a valid PEM value.");
                    }

                    var customRootCa = X509Certificate2.CreateFromPem(normalizedPem);

                    settings.SslSettings = new SslSettings
                    {
                        ServerCertificateValidationCallback = (_, certificate, _, _) =>
                        {
                            if (certificate is null)
                            {
                                return false;
                            }

                            using var chain = new X509Chain();
                            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                            chain.ChainPolicy.CustomTrustStore.Add(customRootCa);

                            using var serverCertificate = new X509Certificate2(certificate);
                            return chain.Build(serverCertificate);
                        }
                    };

                    logger.LogInformation("MongoDB TLS custom root certificate configured from MONGODB_TLS_PEM.");
                }

                var client = new MongoClient(settings);

                logger.LogInformation("MongoDB client configured successfully.");
                return client;
            });
            services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(dbName));

            services.AddScoped<PermissionSeeder>();
            services.AddScoped<RoleSeeder>();
            services.AddScoped<GroupSeeder>();
            services.AddScoped<UserSeeder>();
            services.AddScoped<GroupAliasSeeder>();
            services.AddScoped<QuickLinkSeeder>();
            services.AddScoped<EmailTemplateSeeder>();
            services.AddScoped<ConstantSeeder>();
            services.AddScoped<RoleAliasSeeder>();
            services.AddScoped<AppDocumentSeeder>();

            services.AddHttpContextAccessor();
            services.AddScoped<ICurrentUser, CurrentUser>();
            services.AddScoped<AuditInterceptor>();
            services.AddDbContext<JasperDbContext>((serviceProvider, options) =>
            {
                var mongoClient = serviceProvider.GetRequiredService<IMongoClient>();
                options.UseMongoDB(mongoClient, dbName)
                    .AddInterceptors(serviceProvider.GetRequiredService<AuditInterceptor>());
            });

            services.AddTransient<SeederFactory<JasperDbContext>>();

            services.AddScoped(typeof(IRepositoryBase<>), typeof(RepositoryBase<>));
            services.AddScoped<IPermissionRepository, PermissionRepository>();
            services.AddScoped<IUserArtifactRepository, UserArtifactRepository>();

            return services;
        }

        public static IServiceCollection AddGraphService(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton<GraphServiceClient>(sp =>
            {
                var clientId = configuration.GetNonEmptyValue("AZURE:CLIENT_ID");
                var tenantId = configuration.GetNonEmptyValue("AZURE:TENANT_ID");
                var clientSecret = configuration.GetNonEmptyValue("AZURE:CLIENT_SECRET");

                var credential = new ClientSecretCredential(tenantId, clientId, clientSecret);

                return new GraphServiceClient(credential);
            });

            services.AddScoped<IEmailService, EmailService>();
            services.AddScoped<IEmailTemplateService, EmailTemplateService>();

            return services;
        }

        public static IServiceCollection AddSignalRPostgresBackplane(this IServiceCollection services, IConfiguration configuration)
        {
            var connectionString = configuration.GetValue<string>("DatabaseConnectionString");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ConfigurationException("DatabaseConnectionString is required to use the SignalR Postgres backplane.");
            }

            var channel = configuration.GetValue<string>("SignalR:PostgresChannel") ?? "signalr";
            var instanceId = $"{Environment.MachineName}-{Guid.NewGuid()}";
            var maxPayloadBytes = configuration.GetValue<int?>("SignalR:PostgresMaxPayloadBytes") ?? 7000;
            var outboxPollSeconds = configuration.GetValue<int?>("SignalR:PostgresOutboxPollSeconds") ?? 10;
            var outboxBatchSize = configuration.GetValue<int?>("SignalR:PostgresOutboxBatchSize") ?? 100;
            var outboxRetentionMinutes = configuration.GetValue<int?>("SignalR:PostgresOutboxRetentionMinutes") ?? 1440;
            var outboxMinAgeSeconds = configuration.GetValue<int?>("SignalR:PostgresOutboxMinAgeSeconds") ?? 10;

            services.AddPostgresNotifications(options =>
            {
                options.ConnectionString = connectionString;
                options.ListenChannels = [channel];
                options.DefaultNotifyChannel = channel;
                options.ApplicationName = "Jasper.SignalR";
            });

            services.AddSingleton(new PostgresSignalRBackplaneOptions(
                channel,
                instanceId,
                maxPayloadBytes,
                outboxPollSeconds,
                outboxBatchSize,
                outboxRetentionMinutes,
                outboxMinAgeSeconds));
            services.AddSingleton<UserConnectionTracker>();
            services.AddScoped<OrderReceivedAckNotification>();
            services.AddScoped<OrderSubmittedAckNotification>();
            services.AddScoped<INotificationService, NotificationService>();
            services.AddHostedService<PostgresSignalRNotificationBridge>();

            return services;
        }

        public static IServiceCollection AddAWSConfig(this IServiceCollection services, IConfiguration configuration)
        {
            var region = configuration.GetValue<string>("AWS_REGION");

            if (!string.IsNullOrWhiteSpace(region))
            {
                // For deployed environments
                // Set a high default timeout for the HTTP client, individual invocations can specify shorter timeouts via CancellationToken
                services.AddSingleton<IAmazonLambda>(sp =>
                {
                    var config = new AmazonLambdaConfig
                    {
                        RegionEndpoint = RegionEndpoint.GetBySystemName(region),
                    };

                    var lambdaLongTimeout = configuration.GetValue<int?>("AWS_LAMBDA_LONG_TIMEOUT_MINUTES");
                    if (lambdaLongTimeout.HasValue)
                    {
                        config.Timeout = TimeSpan.FromMinutes(lambdaLongTimeout.Value);
                    }

                    var retryAttempts = configuration.GetValue<int?>("AWS_LAMBDA_RETRY_ATTEMPTS");
                    if (retryAttempts.HasValue)
                    {
                        config.MaxErrorRetry = retryAttempts.Value;
                    }

                    return new AmazonLambdaClient(config);
                });

                services.AddScoped<ILambdaInvokerService, LambdaInvokerService>();
            }

            return services;
        }

        public static IServiceCollection AddHttpClientsAndScvServices(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddTransient<TimingHandler>();
            services.AddSingleton<Authentication.IKeycloakTokenService, KeycloakTokenService>();
            services.AddTransient<CsoBearerTokenHandler>();
            services.AddHttpClient(KeycloakTokenService.HttpClientName)
                .AddHttpMessageHandler<TimingHandler>();
            services.AddOptions<CsoKeycloakClientOptions>()
                .Bind(configuration.GetSection("CsoClientKeycloak"))
                .ValidateDataAnnotations();

            services
                .AddHttpClient<CSOJudicialServices.IJudicialServicesClient, CSOJudicialServices.JudicialServicesClient>((sp, client) =>
                {
                    var options = sp.GetRequiredService<IOptions<CsoOptions>>().Value;
                    client.BaseAddress = new Uri(options.BaseUrl.EnsureEndingForwardSlash());
                })
                .AddHttpMessageHandler<CsoBearerTokenHandler>();

            // JC Interface
            services
                .AddHttpClient<FileServicesClient>(client => { ConfigureHttpClient(client, configuration, "FileServicesClient", 300); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<LookupCodeServicesClient>(client => { ConfigureHttpClient(client, configuration, "LookupServicesClient"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<LocationServicesClient>(client => { ConfigureHttpClient(client, configuration, "LocationServicesClient"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<UserServiceClient>(client => { ConfigureHttpClient(client, configuration, "UserServicesClient"); })
                .AddHttpMessageHandler<TimingHandler>();

            // PCSS
            services
                .AddHttpClient<PCSSLocationServices.LocationServicesClient>(
                    typeof(PCSSLocationServices.LocationServicesClient).FullName,
                    (client) => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSCourtCalendarServices.CourtCalendarServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSJudicialCalendarServices.JudicialCalendarServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSSearchDateServices.SearchDateClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSFileDetailServices.FileDetailClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSLookupServices.LookupServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSReportServices.ReportServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSConfigServices.ConfigurationServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSPersonServices.PersonServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSGlobalNonSittingDaysServices.GlobalNonSittingDaysServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();

            // Transitory Documents
            services
                .AddHttpClient<TdDocumentsServices.TransitoryDocumentsClient>(client => { ConfigureHttpClient(client, configuration, "TD"); })
                .AddHttpMessageHandler<TimingHandler>();

            // Register the wrapper for TransitoryDocumentsClient
            services.AddScoped<ITransitoryDocumentsClientService, TransitoryDocumentsClientService>();

            // Keycloak - configure TD token request options
            services.AddOptions<TdKeycloakClientOptions>()
                .Bind(configuration.GetSection("TDKeycloak"))
                .ValidateDataAnnotations();

            // DARS - Add the cookie handler to forward LogSheetSessionService.Token cookie
            services.AddTransient<DarsCookieHandler>();
            services
                .AddHttpClient<LogNotesServices.LogNotesServicesClient>(client => { ConfigureHttpClient(client, configuration, "DARS"); })
                .AddHttpMessageHandler<TimingHandler>()
                .AddHttpMessageHandler<DarsCookieHandler>();

            services
                .AddHttpClient<TranscriptsServices.TranscriptsServicesClient>(client => { ConfigureHttpClient(client, configuration, "DARS"); })
                .AddHttpMessageHandler<TimingHandler>();
            services
                .AddHttpClient<PCSSTimebankServices.TimebankServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>()
                .ConfigureHttpClient((sp, client) =>
                {
                    // Configure the TimebankServicesClient after creation
                    // This is a workaround since we can't use the UpdateJsonSerializerSettings partial method
                });
            services.AddTransient<PcssUserListResponseHandler>();
            services
                .AddHttpClient<PCSSAuthorizationServices.IAuthorizationServicesClient, PCSSAuthorizationServices.AuthorizationServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>()
                .AddHttpMessageHandler<PcssUserListResponseHandler>();
            services
                .AddHttpClient<PCSSActivityServices.ActivityServicesClient>(client => { ConfigureHttpClient(client, configuration, "PCSS"); })
                .AddHttpMessageHandler<TimingHandler>();

            services.AddHttpContextAccessor();
            services.AddTransient(s => s.GetService<IHttpContextAccessor>()?.HttpContext?.User);
            services.AddScoped<FilesService>();
            services.AddScoped<LookupService>();
            services.AddScoped<LocationService>();
            services.AddScoped<ILocationService>(serviceProvider => serviceProvider.GetRequiredService<LocationService>());
            services.AddScoped<IPcssAuthorizationService, PcssAuthorizationService>();
            services.AddScoped<CourtListService>();
            services.AddScoped<VcCivilFileAccessHandler>();
            services.AddScoped<DarsService>();
            services.AddScoped<ITransitoryDocumentsService, TransitoryDocumentsService>();
            services.AddSingleton<JCUserService>();
            services.AddSingleton<AesGcmEncryption>();
            services.AddSingleton<JudicialCalendarService>();

            services.AddScoped<IDashboardService, DashboardService>();
            services.AddScoped<ITimebankService, TimebankService>();
            services.AddScoped<IDocumentCategoryService, DocumentCategoryService>();
            services.AddScoped<IJudgeService, JudgeService>();
            services.AddScoped<ICsvParser, CsvParser>();
            services.AddScoped<IPcssSyncService, PcssSyncService>();
            services.AddScoped<IPcssConfigService, PcssConfigService>();
            services.AddScoped<IAntiVirusService, ClamAvAntiVirusService>();
            services.AddScoped<IFileUploadProcessor, FileUploadProcessor>();
            services.AddScoped<IExcelParser, ExcelParser>();

            var connectionString = configuration.GetValue<string>("MONGODB_CONNECTION_STRING");
            if (!string.IsNullOrEmpty(connectionString))
            {
                services.AddScoped<ICrudService<PermissionDto>, PermissionService>();
                services.AddScoped<ICrudService<RoleDto>, RoleService>();
                services.AddScoped<ICrudService<GroupDto>, GroupService>();
                services.AddScoped<ICaseService, CaseService>();
                services.AddScoped<IUserService, UserService>();
                services.AddScoped<IAppDocumentService, AppDocumentService>();
                services.AddScoped<IConfigurationService, ConfigurationService>();
                services.AddScoped<IDarsService, DarsService>();
                services.AddScoped<IBinderFactory, BinderFactory>();
                services.AddScoped<IBinderService, BinderService>();
                services.AddScoped<IGroupService, GroupService>();
                services.AddScoped<IRoleService, RoleService>();
                services.AddScoped<ICourtLocationService, CourtLocationService>();
                services.AddScoped<ICourtFileService, CourtFileService>();
                services.AddScoped<IUserArtifactService, UserArtifactService>();
                services.AddTransient<IQuickLinkService, QuickLinkService>();
                services.AddTransient<IOrderService, OrderService>();
                services.AddTransient<IRecurringJob, SyncDocumentCategoriesJob>();
                services.AddTransient<IRecurringJob, SyncAssignedCasesJob>();
                services.AddTransient<SendOrderNotificationJob>();
                services.AddTransient<SubmitOrderJob>();
                services.AddTransient<IRecurringJob, PrimePcssUserCacheJob>();
                services.AddTransient<IRecurringJob, RetryErroredOrderSubmitJob>();
                services.AddTransient<IRecurringJob, RetryUrgentErroredOrderSubmitJob>();
                services.AddTransient<IRecurringJob, OrderReminderJob>();
                services.AddTransient<IRecurringJob, PopulateJudicialBinderDocumentFieldsJob>();
                services.AddTransient<IRecurringJob, CleanupSignalRMessagesJob>();
                services.AddTransient<IRecurringJob, SyncCourtLocationsJob>();

                services.AddHostedService<HangfireJobRegistrationService>();
            }

            return services;
        }

        public static IServiceCollection AddHangfire(this IServiceCollection services, IConfiguration configuration)
        {
            var connectionString = configuration.GetValue<string>("DatabaseConnectionString");
            if (string.IsNullOrEmpty(connectionString))
            {
                return services;
            }

            var submitOrderRetryCount = configuration
                .GetSection("JOBS:SubmitOrder")
                .Get<JobsSubmitOrderOptions>()?.RetryCount
                ?? new JobsSubmitOrderOptions().RetryCount;

            if (!JobFilterProviders.Providers.OfType<SubmitOrderJobRetryFilterProvider>().Any())
            {
                JobFilterProviders.Providers.Add(new SubmitOrderJobRetryFilterProvider(submitOrderRetryCount));
            }

            services.AddHangfire(config => config
                .UsePostgreSqlStorage(c => c
                    .UseNpgsqlConnection(connectionString), new PostgreSqlStorageOptions
                    {
                        SchemaName = "hangfire",
                        QueuePollInterval = TimeSpan.FromSeconds(15),
                        JobExpirationCheckInterval = TimeSpan.FromMinutes(30),
                        CountersAggregateInterval = TimeSpan.FromMinutes(5),
                        PrepareSchemaIfNecessary = true,
                        EnableTransactionScopeEnlistment = true
                    }));

            services.AddHangfireServer(options =>
            {
                options.WorkerCount = Math.Max(1, Environment.ProcessorCount / 4);
                options.SchedulePollingInterval = TimeSpan.FromSeconds(30);
            });

            return services;
        }

        public static IServiceCollection AddClamAv(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton<IClamClient>(sp =>
            {
                var clamAvHost = configuration.GetNonEmptyValue("CLAM_AV:HOST");
                if (!int.TryParse(configuration.GetNonEmptyValue("CLAM_AV:PORT"), out int clamAvPort))
                {
                    throw new ConfigurationException("CLAM_AV:PORT must be a valid integer.");
                }
                return new ClamClient(clamAvHost, clamAvPort);
            });

            services.AddHealthChecks()
                .AddCheck<ClamAvHealthCheck>("clamav");

            return services;
        }

        public static void ConfigureHttpClient(HttpClient client, IConfiguration configuration, string prefix, int timeoutInSecs = 100)
        {
            var apigwUrl = configuration.GetValue<string>("AWS_API_GATEWAY_URL");
            var apigwKey = configuration.GetValue<string>("AWS_API_GATEWAY_API_KEY");
            var authorizerKey = configuration.GetValue<string>("AuthorizerKey");

            client.Timeout = TimeSpan.FromSeconds(timeoutInSecs);

            // Defaults to BC Gov API if any config setting is missing
            if (string.IsNullOrWhiteSpace(apigwUrl) || string.IsNullOrWhiteSpace(apigwKey) || string.IsNullOrWhiteSpace(authorizerKey))
            {
                if (prefix != "TD")
                {
                    client.DefaultRequestHeaders.Authorization = new BasicAuthenticationHeaderValue(
                    configuration.GetNonEmptyValue($"{prefix}:Username"),
                    configuration.GetNonEmptyValue($"{prefix}:Password"));
                }
                client.BaseAddress = new Uri(configuration.GetNonEmptyValue($"{prefix}:Url").EnsureEndingForwardSlash());
            }
            // Requests are routed to JASPER's API Gateway. Lambda functions are triggered by these requests and are responsible for communicating with the BC Gov API.
            else
            {
                client.BaseAddress = new Uri(apigwUrl.EnsureEndingForwardSlash());
                client.DefaultRequestHeaders.Add(X_APIGW_KEY_HEADER, apigwKey);
                client.DefaultRequestHeaders.Add(X_ORIGIN_VERIFY_HEADER, authorizerKey);
                // The prefix will help determine where will the request is routed (e.g. lookup, CatsAPI or DARS)
                client.DefaultRequestHeaders.Add(X_TARGET_APP, prefix);
            }
        }
    }
}
