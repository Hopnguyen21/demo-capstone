using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartFarm.Api.Extensions;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Ai;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Api.Controllers;

[ApiController, Authorize(Roles = "FarmOwner,Farmer")]
public sealed class AiAdvisoryController(IAiAdvisoryService service) : ControllerBase
{
    // API catalog #84
    [HttpGet("api/v1/zones/{zoneId:guid}/ai/context")]
    public async Task<ActionResult<AiZoneContext>> Context(Guid zoneId, CancellationToken cancellationToken) =>
        Ok(await service.GetContextAsync(User.GetUserId(), User.GetTenantId(), zoneId, cancellationToken));

    // API catalog #85. Only the Farm Owner consults AI; assigned Farmers read the Zone context only.
    [Authorize(Roles = "FarmOwner")]
    [HttpPost("api/v1/zones/{zoneId:guid}/ai/ask")]
    public async Task<ActionResult<AiRecommendationView>> Ask(Guid zoneId, AskAiRequest request, CancellationToken cancellationToken)
    {
        var result = await service.AskAsync(User.GetUserId(), User.GetTenantId(), zoneId, new AskAiCommand(request.Question, ConversationId: request.ConversationId), cancellationToken);
        return Created($"/api/v1/zones/{zoneId}/ai/history", result);
    }

    [Authorize(Roles = "FarmOwner")]
    [HttpGet("api/v1/zones/{zoneId:guid}/ai/conversations")]
    public async Task<IActionResult> Conversations(Guid zoneId, CancellationToken ct) => Ok(await service.ListConversationsAsync(User.GetUserId(), User.GetTenantId(), zoneId, ct));

    [Authorize(Roles = "FarmOwner")]
    [HttpGet("api/v1/zones/{zoneId:guid}/ai/conversations/{conversationId:guid}")]
    public async Task<IActionResult> ConversationHistory(Guid zoneId, Guid conversationId, CancellationToken ct) => Ok(await service.GetConversationHistoryAsync(User.GetUserId(), User.GetTenantId(), zoneId, conversationId, ct));

    [Authorize(Roles = "FarmOwner")]
    [HttpPost("api/v1/zones/{zoneId:guid}/ai/conversations")]
    public async Task<IActionResult> CreateConversation(Guid zoneId, CreateAiConversationRequest request, CancellationToken ct) => Ok(await service.CreateConversationAsync(User.GetUserId(), User.GetTenantId(), zoneId, request.Title, ct));

    [Authorize(Roles = "FarmOwner")]
    [HttpDelete("api/v1/zones/{zoneId:guid}/ai/conversations/{conversationId:guid}")]
    public async Task<IActionResult> ArchiveConversation(Guid zoneId, Guid conversationId, CancellationToken ct) { await service.ArchiveConversationAsync(User.GetUserId(), User.GetTenantId(), zoneId, conversationId, ct); return NoContent(); }

    // API catalog #86. Accepted means the Owner authorized an asynchronous control command, not that hardware ran.
    [Authorize(Roles = "FarmOwner")]
    [HttpPost("api/v1/zones/{zoneId:guid}/ai/apply-recommendation")]
    public async Task<ActionResult<AiDecisionResult>> Decide(Guid zoneId, [FromBody] DecideAiRecommendationRequest request, CancellationToken cancellationToken)
    {
        if (request.Decision is null)
            return BadRequest(new { message = "Trường Decision (Accepted, Rejected, Ignored, MoreAnalysisRequested) là bắt buộc." });

        var result = await service.DecideAsync(User.GetUserId(), User.GetTenantId(), zoneId,
            new DecideRecommendationCommand(request.RecommendationId, request.Decision.Value, request.Reason, request.FollowUpQuestion), cancellationToken);
        return result.Command is null ? Ok(result) : Accepted($"/api/v1/zones/{zoneId}/actuators/{result.Command.ActuatorId}/status", result);
    }

    // API catalog #87
    [Authorize(Roles = "FarmOwner")]
    [HttpGet("api/v1/zones/{zoneId:guid}/ai/history")]
    public async Task<ActionResult<AiHistoryView>> History(Guid zoneId, CancellationToken cancellationToken) =>
        Ok(await service.GetHistoryAsync(User.GetUserId(), User.GetTenantId(), zoneId, cancellationToken));

    // API catalog #88. This hides UI history and retains audit rows.
    [Authorize(Roles = "FarmOwner")]
    [HttpDelete("api/v1/zones/{zoneId:guid}/ai/history")]
    public async Task<IActionResult> HideHistory(Guid zoneId, CancellationToken cancellationToken)
    {
        await service.HideHistoryAsync(User.GetUserId(), User.GetTenantId(), zoneId, cancellationToken);
        return NoContent();
    }
}

public sealed class AskAiRequest
{
    [Required, StringLength(2000, MinimumLength = 3)]
    public string Question { get; init; } = string.Empty;
    public Guid? ConversationId { get; init; }
}

public sealed class CreateAiConversationRequest { [StringLength(200)] public string? Title { get; init; } }

public sealed class DecideAiRecommendationRequest
{
    [Required]
    public Guid RecommendationId { get; init; }

    [Required]
    public AiRecommendationDecisionType? Decision { get; init; }

    [StringLength(1000)] public string? Reason { get; init; }
    [StringLength(2000, MinimumLength = 3)] public string? FollowUpQuestion { get; init; }
}
