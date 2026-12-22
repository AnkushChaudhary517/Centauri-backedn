using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DataModel;
using Amazon.DynamoDBv2.DocumentModel;
using CentauriSeo.Core.Entitites;
using CentauriSeo.Core.Models.Output;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.Json.Serialization;
using static System.Net.Mime.MediaTypeNames;

namespace CentauriSeo.Infrastructure.Services
{
    public class DynamoDbService : IDynamoDbService
    {
        private readonly DynamoDBContext _context;
        private readonly ILogger<DynamoDbService> _logger;

        public DynamoDbService(IAmazonDynamoDB dynamoDb, ILogger<DynamoDbService> logger)
        {
            _context = new DynamoDBContext(dynamoDb);
            _logger = logger;
        }

        public async Task CreateUserSubscription(CentauriUserSubscription centauriUserSubscription)
        {
            // Create new subscription
            centauriUserSubscription.UserId = centauriUserSubscription.UserId; // Ensure UserId is set
            await _context.SaveAsync(centauriUserSubscription);
            _logger.LogInformation("User subscription created: {UserId}", centauriUserSubscription.UserId);
        }
        public async Task CreateUserAsync(CentauriUser user)
        {
            user.Id = Guid.NewGuid().ToString();
            await _context.SaveAsync(user);
            _logger.LogInformation("User created: {UserId}", user.Id);
        }

        public async Task<CentauriUser?> GetUserAsync(string userId)
        {

            var conditions = new List<ScanCondition>
            {
                new ScanCondition("Id", ScanOperator.Equal, userId)
            };

            var results = await _context.ScanAsync<CentauriUser>(conditions).GetRemainingAsync();
            var user = results.FirstOrDefault();
            return user;
        }

        public async Task<CentauriUser?> GetUserByEmail(string email)
        {
            try
            {
                var scanConditions = new List<ScanCondition>
                {
                    new ScanCondition("Email", ScanOperator.Equal, email?.ToLower())
                };

                var results = await _context.ScanAsync<CentauriUser>(scanConditions).GetRemainingAsync();
                return results.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving user by email: {Email}", email);
                return null;
            }
        }

        public async Task<List<CentauriUser>> GetAllUsersAsync()
        {

            var conditions = new List<ScanCondition>();
            var users = await _context.ScanAsync<CentauriUser>(conditions).GetRemainingAsync();
            return users;
        }

        public async Task UpdateUserAsync(CentauriUser user)
        {
            await _context.SaveAsync(user);
            _logger.LogInformation("User updated: {UserId}", user.Id);
        }

        public async Task DeleteUserAsync(string userId, string email)
        {
            await _context.DeleteAsync<CentauriUser>(userId,email);
            _logger.LogInformation("User deleted: {UserId}", userId);
        }

        public async Task<string> GetPrompt(string promptName)
        {
            try
            {
                var conditions = new List<ScanCondition>
            {
                new ScanCondition("PromptName", ScanOperator.Equal, promptName)
            };

                var results = await _context.ScanAsync<CentauriPrompt>(conditions).GetRemainingAsync();
                var prompt = results.FirstOrDefault();
                return prompt?.Value;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving prompt: {PromptName}", promptName);
                return null;
            }
            
        }

        public async Task SavePastResponseForUser(string userId,string requestId, string response)
        {
            try
            {
                await _context.SaveAsync(new CentauriPastAnalysis()
                {
                    UserId = userId,
                    Responses = response,
                    RequestId = requestId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error saving past response for user : {userId}");
                return;
            }
            
        }

        public async Task<List<PastAnalysisResponse>> GetPastResponsesForUser(string userId)
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
                NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
            };
            try
            {
                var conditions = new List<ScanCondition>
            {
                new ScanCondition("UserId", ScanOperator.Equal, userId)
            };
                List<PastAnalysisResponse> pastResponses = new List<PastAnalysisResponse>();
                var result = await _context.ScanAsync<CentauriPastAnalysis>(conditions).GetRemainingAsync();
                result?.ForEach(r =>
                {
                    try
                    {
                        var d = System.Text.Json.JsonSerializer.Deserialize<PastAnalysisResponse>(r.Responses, options);
                        pastResponses.Add(d);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error deserializing past response for user : {userId}, requestId: {r.RequestId}");
                    }
                });
                return pastResponses;
            }
            catch (Exception ex)
            { 
                _logger.LogError(ex, $"Error retrieving past responses for user : {userId}");
                return null;
            }
        }

        public async Task SaveRecommendationCachedContentName(string name)
        {
            try
            {
                await _context.SaveAsync(new CentauriCachedContent()
                {
                    Name = "cachedContentName",
                    Value = name,
                    Expiry = DateTime.UtcNow.AddHours(24) // Set expiry time for 24 hours
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error saving recommendation cached content name");
                return;
            }
        }

        public async Task<string> GetRecommendationCachedContentName()
        {
            try
            {
                var result = await _context.LoadAsync<CentauriCachedContent>("cachedContentName");
                if (result != null && DateTime.UtcNow >= result.Expiry)
                {
                    await _context.DeleteAsync<CentauriCachedContent>("cachedContentName");
                    return null;
                }
                return result?.Value;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error retrieving recommendation cached content name");
                return null;
            }
        }
    }
}
