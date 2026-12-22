using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DataModel;
using Amazon.S3;
using Centauri.ContentArchitect.Backend.Configuration;
using Centauri.ContentArchitect.Backend.Controllers;
using Centauri.ContentArchitect.Backend.Services;
using Centauri.ContentArchitect.Backend.Services.Calculators;
using Centauri.ContentArchitect.Backend.Services.Clients;
using Centauri.ContentArchitect.Backend.Services.Parsers;
using Centauri_Api.Impl;
using Centauri_Api.Interface;
using Centauri_Api.Middleware;
using CentauriSeo.Application.Pipeline;
using CentauriSeo.Application.Services;
using CentauriSeo.Core.Invoice;
using CentauriSeo.Core.Models.Utilities;
using CentauriSeo.Core.Modules.Notification;
using CentauriSeo.Core.Modules.Payment;
using CentauriSeo.Infrastructure.Data;
using CentauriSeo.Infrastructure.LlmClients;
using CentauriSeo.Infrastructure.Logging;
using CentauriSeo.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Stripe;
using System.Text;
using IDynamoDbService = CentauriSeo.Infrastructure.Services.IDynamoDbService;
using CAIGeminiClient = Centauri.ContentArchitect.Backend.Services.IGeminiClient;
using CAGeminiClient = Centauri.ContentArchitect.Backend.Services.Clients.GeminiClient;
using CAISitemapService = Centauri.ContentArchitect.Backend.Services.ISitemapService;
using CASitemapService = Centauri.ContentArchitect.Backend.Services.Parsers.SitemapService;

var builder = WebApplication.CreateBuilder(args);
var awsOptions = builder.Configuration.GetAWSOptions();
builder.Services.AddDefaultAWSOptions(awsOptions);

// Content Architect configuration
builder.Services.Configure<DataForSeoOptions>(builder.Configuration.GetSection("ExternalApis:DataForSeo"));
builder.Services.Configure<GoogleAdsOptions>(builder.Configuration.GetSection("ExternalApis:GoogleAds"));

builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection("ExternalApis:Gemini"));
builder.Services.Configure<SearchConsoleOptions>(builder.Configuration.GetSection("ExternalApis:SearchConsole"));
builder.Services.Configure<AnalysisOptions>(builder.Configuration.GetSection("Analysis"));

// DynamoDB client
builder.Services.AddAWSService<IAmazonDynamoDB>();

// DynamoDBContext for DI
builder.Services.AddSingleton<IDynamoDBContext, DynamoDBContext>();
builder.Services.AddControllers()
    .AddApplicationPart(typeof(AnalysisController).Assembly);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSwaggerGen(options =>
{
    options.CustomSchemaIds(type =>
    {
        var fullName = type.FullName ?? type.Name;
        return fullName.Replace('+', '.');
    });
});
builder.Services.AddAWSService<IAmazonDynamoDB>();
builder.Services.AddSingleton<AiUsageRepository>();
builder.Services.AddSingleton<AiCallTracker>();
builder.Services.AddSingleton<IInvoiceService,CentauriSeo.Core.Invoice.InvoiceService>();
builder.Services.AddSingleton<IPdfService, CentauriSeo.Core.Invoice.PdfService>();

// Content Architect services
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IContentArchitectService, ContentArchitectService>();
builder.Services.AddScoped<IKeywordCalculator, KeywordCalculator>();
builder.Services.AddScoped<KeywordDifficultyCalculator>();
builder.Services.AddScoped<IndexabilityCalculator>();
builder.Services.AddScoped<TrafficPotentialCalculator>();
builder.Services.AddScoped<QuestionCoverageCalculator>();
builder.Services.AddScoped<ContentGapCalculator>();
builder.Services.AddScoped<EeatInformationGainCalculator>();

var useGoogleAds = builder.Configuration.GetValue<bool>("UseGoogleAdsClient", false);
if (useGoogleAds)
{
    builder.Services.AddScoped<IKeywordDataClient, GoogleAdsClient>();
    builder.Services.AddScoped<ISerpDataClient, GoogleAdsClient>();
    // Google Ads does not publish referring-domain or authority metrics.  Use the
    // configured backlink provider for those inputs so keyword difficulty is not
    // calculated from default zeroes.
    builder.Services.AddScoped<IBacklinkDataClient, DataForSeoClient>();
}
else
{
    builder.Services.AddScoped<IKeywordDataClient, DataForSeoClient>();
    builder.Services.AddScoped<ISerpDataClient, DataForSeoClient>();
    builder.Services.AddScoped<IBacklinkDataClient, DataForSeoClient>();
}
builder.Services.AddScoped<ISearchConsoleClient, GoogleSearchConsoleClient>();
builder.Services.AddScoped<IPublicIndexabilityClient, PublicIndexabilityClient>();
builder.Services.AddScoped<CAIGeminiClient, CAGeminiClient>();
builder.Services.AddScoped<IWebPageParser, HtmlWebPageParser>();
builder.Services.AddScoped<CAISitemapService, CASitemapService>();

// CORS - allow React dev origin by default, configurable via appsettings.json
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() 
                     ?? new[] { "http://localhost:8080", "http://localhost:8081", "https://api.getcentauri.com","https://www.getcentauri.com/" };

builder.Services.AddCors(options =>
{
    options.AddPolicy("DefaultCorsPolicy", policy =>
    {
        policy.WithOrigins(
            "https://getcentauri.com",
            "https://www.getcentauri.com",
            "http://localhost:8080",
            "http://localhost:8081"
          )
          .AllowAnyHeader()
          .AllowAnyMethod();
    });
});

//// register EF Core Sqlite for caching
//var connectionString = builder.Configuration.GetConnectionString("LlmCache") 
//                       ?? "Data Source=llmcache.db";
//builder.Services.AddDbContext<LlmCacheDbContext>(options =>
//    options.UseSqlite(connectionString));

// register cache service
builder.Services.AddSingleton<ILlmCacheService, InMemoryCacheService>();

// register centralized cache manager with configuration support
builder.Services.AddSingleton<ILlmCacheManager, LlmCacheManager>();

// register enhanced logging service
builder.Services.AddSingleton(typeof(ILlmLogger), typeof(LlmLogger));

// register mock data service
builder.Services.AddSingleton<IMockDataService, MockDataService>();

// JWT Configuration
var jwtSettings = builder.Configuration.GetSection("JwtSettings");
var secretKey = jwtSettings.GetValue<string>("SecretKey") ?? "your-secret-key-that-is-at-least-32-characters-long-for-hs256";

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!))
    };
});

var groqApiKey = Environment.GetEnvironmentVariable("CentauriGroqApiKey");

if (string.IsNullOrEmpty(groqApiKey))
{
    await (new FileLogger()).LogErrorAsync("GroqApi key is not set.");
    throw new Exception("GROQ_API_KEY is not set");
}
builder.Services.AddHttpClient<GroqClient>(c =>
{
    c.BaseAddress = new Uri("https://api.groq.com");
    c.DefaultRequestHeaders.Add("Authorization", $"Bearer {groqApiKey}");

});

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IAnalysisProgressReporter, MemoryAnalysisProgressReporter>();
var openAiKey = builder.Configuration["OpenAiKey"]?.DecodeBase64();

builder.Services.AddHttpClient();

builder.Services.AddTransient<CentauriSeo.Infrastructure.LlmClients.GeminiClient>(sp =>
{
    var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient();
    return new CentauriSeo.Infrastructure.LlmClients.GeminiClient(
        http,
        sp.GetRequiredService<ILlmCacheService>(),
        sp.GetRequiredService<IConfiguration>(),
        sp.GetRequiredService<AiCallTracker>(),
        sp.GetRequiredService<IHttpContextAccessor>(),
        sp.GetRequiredService<ILlmCacheManager>(),
        sp.GetRequiredService<ILogger<LlmLogger>>(),
        sp.GetRequiredService<IDynamoDbService>());
});

builder.Services.AddScoped<CAIGeminiClient, CAGeminiClient>();

builder.Services.AddHttpClient<OpenAiClient>(c =>
{
    c.BaseAddress = new Uri("https://api.openai.com");
    c.DefaultRequestHeaders.Add("Authorization", $"Bearer {openAiKey}");
});

builder.Services.AddHttpClient<PerplexityClient>(c =>
{
    c.BaseAddress = new Uri("https://api.perplexity.ai");
    c.DefaultRequestHeaders.Add("Authorization", "Bearer YOUR_KEY");
});
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<IEmailVerificationRepository,EmailVerificationRepository>();
builder.Services.AddSingleton<EmailVerificationService>();

// register orchestrator service
builder.Services.AddSingleton<Phase1And2OrchestratorService>();
builder.Services.AddDefaultAWSOptions(builder.Configuration.GetAWSOptions());
// Register DynamoDB client for DI
builder.Services.AddAWSService<IAmazonDynamoDB>();

// Register DynamoDB context
builder.Services.AddSingleton(provider =>
{
    var dynamoDb = provider.GetRequiredService<IAmazonDynamoDB>();
    return new DynamoDBContext(dynamoDb);
});


// Register your repository
builder.Services.AddSingleton<IDynamoDbService, DynamoDbService>();
// Register feedback service
builder.Services.AddSingleton<IRecommendationFeedbackService, RecommendationFeedbackService>();

builder.Services.AddSingleton<IRazorpayService, RazorpayService>();
// Application services
builder.Services.AddSingleton<CentauriSeo.Infrastructure.Services.ISitemapService, CentauriSeo.Infrastructure.Services.SitemapService>();
builder.Services.AddSingleton<IGeminiService, GeminiService>();

builder.Services.AddSingleton<IAuthService, AuthService>();
builder.Services.AddSingleton<Centauri_Api.Interface.ITokenService, Centauri_Api.Impl.TokenService>();

// Register billing services & repositories (DynamoDB client is already registered earlier)
//builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.StripeService>();
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.Repositories.SubscriptionRepository>();
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.Repositories.CreditLedgerRepository>();
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.Repositories.ArticleRepository>();
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.Repositories.ProcessedEventRepository>();

// Business services
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.CreditService>();
builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.ArticleUsageService>();
//builder.Services.AddSingleton<CentauriSeo.Core.Modules.Billing.BillingService>();

var app = builder.Build();
app.UseRouting();
// Keep CORS outside the exception middleware so API-generated error responses
// retain Access-Control-Allow-Origin instead of looking like browser CORS errors.
app.UseCors("DefaultCorsPolicy");
app.UseMiddleware<GlobalExceptionMiddleware>();
app.UseMiddleware<UserContextMiddleware>();
// Ensure database created (simple and safe)
//using (var scope = app.Services.CreateScope())
//{
//    var db = scope.ServiceProvider.GetRequiredService<LlmCacheDbContext>();
//    db.Database.EnsureCreated();
//}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseAuthentication();              // since you configured JWT
app.UseAuthorization();
app.MapControllers();
app.Run();


