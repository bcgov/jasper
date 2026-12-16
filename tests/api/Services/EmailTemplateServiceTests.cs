using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Bogus;
using Hangfire;
using Hangfire.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Scv.Api.Jobs;
using Scv.Api.Services;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Xunit;

namespace tests.api.Services;

public class EmailTemplateServiceTests
{
    private readonly Mock<IRepositoryBase<EmailTemplate>> _mockEmailTemplateRepo;
    private readonly Mock<IEmailService> _mockEmailService;
    private readonly Mock<IConfiguration> _mockConfiguration;
    private readonly Mock<ILogger<EmailTemplateService>> _mockLogger;
    private readonly EmailTemplateService _emailTemplateService;
    private readonly Faker _faker;

    public EmailTemplateServiceTests()
    {
        _mockEmailTemplateRepo = new Mock<IRepositoryBase<EmailTemplate>>();
        _mockEmailService = new Mock<IEmailService>();
        _mockConfiguration = new Mock<IConfiguration>();
        _mockLogger = new Mock<ILogger<EmailTemplateService>>();
        _faker = new Faker();

        var mockServiceAccountSection = new Mock<IConfigurationSection>();
        mockServiceAccountSection.Setup(s => s.Value).Returns(_faker.Internet.Email());
        _mockConfiguration.Setup(c => c.GetSection("AZURE:SERVICE_ACCOUNT")).Returns(mockServiceAccountSection.Object);

        _emailTemplateService = new EmailTemplateService(
            _mockEmailTemplateRepo.Object,
            _mockEmailService.Object,
            _mockConfiguration.Object,
            _mockLogger.Object);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithValidTemplate_SendsEmail()
    {
        var templateName = EmailTemplate.ORDER_RECEIVED;
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var lastName = _faker.Name.LastName();
        var data = new { CaseFileNumber = caseFileNumber, LastName = lastName };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Order Received for {{case_file_number}}",
            Body = "Dear Judge {{last_name}}, Your order for case {{case_file_number}} has been received."
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber)),
            It.Is<string>(body => body.Contains(lastName) && body.Contains(caseFileNumber)),
            null,
            It.IsAny<IEnumerable<string>>(),
            null),
            Times.Once);
    }

    [Theory]
    [InlineData("lz-dev", "DEV", "Operations job alert")]
    [InlineData("lz-test", "TEST", "Operations job alert")]
    [InlineData("lz-prod", "PROD", "[PROD] [dev] Operations job alert")]
    [InlineData(null, "UNKNOWN", "Operations job alert")]
    [InlineData("unrecognized", "UNKNOWN", "Operations job alert")]
    public async Task SendEmailTemplateAsync_PrefixesBothStoredFailureEmailSubjects(
        string deploymentEnvironment, string expectedPrefix, string configuredSubject)
    {
        const string recipient = "support@test.com";
        const string orderId = "order-<id>";
        const string rawCsoResponse = "Private CSO response body";
        _mockConfiguration.SetupGet(c => c["DEPLOYMENT_ENVIRONMENT"]).Returns(deploymentEnvironment);
        _mockConfiguration.SetupGet(c => c["ASPNETCORE_ENVIRONMENT"]).Returns("Production");
        _mockEmailTemplateRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync((Expression<Func<EmailTemplate, bool>> predicate) => EmailTemplate.ALL_EMAIL_TEMPLATES.Where(predicate.Compile()));

        var backgroundJob = new BackgroundJob("job-123", Job.FromExpression<SubmitOrderJob>(job => job.Execute(orderId)), DateTime.UtcNow);
        var genericData = JobFailureEmailFilterAttribute.CreateEmailData(backgroundJob, new Exception(rawCsoResponse), configuredSubject);
        await _emailTemplateService.SendEmailTemplateAsync(EmailTemplate.JOB_FAILURE, recipient, genericData);
        await _emailTemplateService.SendEmailTemplateAsync(EmailTemplate.ORDER_SUBMISSION_FAILED, recipient, new
        {
            OrderId = orderId,
            JudgeName = "Judge A & B",
            PackageId = 12345,
            CourtListType = "<court>",
            ErrorMessage = Assert.Single(new DeskOrderExtractionFailure().Errors)
        });

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(), recipient, $"[{expectedPrefix}] Operations job alert",
            It.Is<string>(body => body.Contains("Order submission failed. See application logs for details.")
                && body.Contains("order-&lt;id&gt;") && !body.Contains(rawCsoResponse)), null, null, null), Times.Once);
        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(), recipient, $"[{expectedPrefix}] Order Submission Failed for Judge Judge A & B - Package # 12345",
            It.Is<string>(body => body.Contains("order-&lt;id&gt;") && body.Contains("&lt;court&gt;")
                && body.Contains("The order was not sent to CSO.")), null, null, null), Times.Once);
    }

    [Theory]
    [InlineData(true, "Admin<&> Name", "Priority Order (Urgent)  Victoria & Area 12-3 has been manually assigned to you.")]
    [InlineData(false, null, "Order Victoria & Area 12-3 has been manually assigned to you.")]
    public async Task ManualReassignmentEmail_RendersAnEncodedBodyAndUsesSupportCc(
        bool isPriority, string administratorName, string subject)
    {
        _mockEmailTemplateRepo.Setup(repo => repo.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync((Expression<Func<EmailTemplate, bool>> filter) =>
                EmailTemplate.ALL_EMAIL_TEMPLATES.Where(filter.Compile()));

        await _emailTemplateService.SendEmailTemplateAsync(EmailTemplate.ORDER_MANUAL_REASSIGNMENT,
            "judge@example.com", new
            {
                JudgeName = "A & B",
                AdministratorName = administratorName,
                LocationName = "Victoria & Area",
                CaseFileNumber = "12-3",
                IsPriority = isPriority,
                PriorityTypeDesc = "Urgent",
                SupportAccount = "support@example.com"
            });

        var assignmentText = administratorName is null
            ? "manually assigned to you by an administrator."
            : "manually assigned to you by an administrator (Admin&lt;&amp;&gt; Name).";
        _mockEmailService.Verify(service => service.SendEmailAsync(
            It.IsAny<string>(), "judge@example.com", subject,
            It.Is<string>(body => body.Contains(assignmentText) && body.Contains("A &amp; B") &&
                body.Contains("Victoria &amp; Area")), null,
            It.Is<IEnumerable<string>>(cc => cc.SequenceEqual(new[] { "support@example.com" })), null), Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithNonExistentTemplate_LogsWarningAndDoesNotSendEmail()
    {
        var templateName = _faker.Lorem.Sentence();
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            null,
            It.IsAny<IEnumerable<string>>(),
            null),
            Times.Never);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("not found")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithNullTemplateResult_LogsWarningAndDoesNotSendEmail()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"F-{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync((IEnumerable<EmailTemplate>)null);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            null,
            It.IsAny<IEnumerable<string>>(),
            null),
            Times.Never);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithEmailServiceException_LogsError()
    {
        var templateName = _faker.Lorem.Word();

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = _faker.Lorem.Sentence(),
            Body = _faker.Lorem.Paragraph()
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        _mockEmailService
            .Setup(s => s.SendEmailAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                null,
                It.IsAny<IEnumerable<string>>(),
                null))
            .ThrowsAsync(new Exception("Email send failed"));

        await _emailTemplateService.SendEmailTemplateAsync(templateName, null, null);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Failed to send")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithComplexTemplate_RendersAllVariables()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var lastName = _faker.Name.LastName();
        var firstName = _faker.Name.FirstName();
        var courtLocation = _faker.Address.City();
        var data = new
        {
            CaseFileNumber = caseFileNumber,
            LastName = lastName,
            FirstName = firstName,
            CourtLocation = courtLocation
        };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Case {{case_file_number}} - {{last_name}}",
            Body = "Hello {{first_name}} {{last_name}}, Your case {{case_file_number}} at {{court_location}} is ready."
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber) && subj.Contains(lastName)),
            It.Is<string>(body => body.Contains(firstName) && body.Contains(lastName) && body.Contains(caseFileNumber) && body.Contains(courtLocation)),
            null,
            It.IsAny<IEnumerable<string>>(),
            null),
            Times.Once);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("sent.")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithEmptyData_RendersTemplateWithoutVariables()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var data = new { };
        var staticSubject = _faker.Lorem.Sentence();
        var staticBody = _faker.Lorem.Paragraph();

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = staticSubject,
            Body = staticBody
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            staticSubject,
            staticBody,
            null,
            It.IsAny<IEnumerable<string>>(),
            null),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithCcField_SendsEmailWithCc()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var supportEmail = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber, SupportAccount = supportEmail };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Case {{case_file_number}}",
            Body = "Your case {{case_file_number}} is ready.",
            Cc = "{{support_account}}"
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber)),
            It.IsAny<string>(),
            null,
            It.Is<IEnumerable<string>>(cc => cc != null && cc.Any(e => e == supportEmail)),
            null),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithMultipleCcEmails_SendsEmailWithAllCcs()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var supportEmail1 = _faker.Internet.Email();
        var supportEmail2 = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber, SupportAccounts = $"{supportEmail1},{supportEmail2}" };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Case {{case_file_number}}",
            Body = "Your case {{case_file_number}} is ready.",
            Cc = "{{support_accounts}}"
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber)),
            It.IsAny<string>(),
            null,
            It.Is<IEnumerable<string>>(cc => cc != null && cc.Any(e => e == supportEmail1) && cc.Any(e => e == supportEmail2)),
            null),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithEmptyCcField_SendsEmailWithoutCc()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber, SupportAccount = "" };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Case {{case_file_number}}",
            Body = "Your case {{case_file_number}} is ready.",
            Cc = "{{support_account}}"
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber)),
            It.IsAny<string>(),
            null,
            null,
            null),
            Times.Once);
    }

    [Fact]
    public async Task SendEmailTemplateAsync_WithNoCcField_SendsEmailWithoutCc()
    {
        var templateName = _faker.Lorem.Word();
        var recipient = _faker.Internet.Email();
        var caseFileNumber = $"{_faker.Random.Number(1000, 9999)}";
        var data = new { CaseFileNumber = caseFileNumber };

        var emailTemplate = new EmailTemplate
        {
            TemplateName = templateName,
            Subject = "Case {{case_file_number}}",
            Body = "Your case {{case_file_number}} is ready."
        };

        _mockEmailTemplateRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<EmailTemplate, bool>>>()))
            .ReturnsAsync([emailTemplate]);

        await _emailTemplateService.SendEmailTemplateAsync(templateName, recipient, data);

        _mockEmailService.Verify(s => s.SendEmailAsync(
            It.IsAny<string>(),
            recipient,
            It.Is<string>(subj => subj.Contains(caseFileNumber)),
            It.IsAny<string>(),
            null,
            null,
            null),
            Times.Once);
    }
}
