using Elyspio.Utils.Results.AspNetCore;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Services;
using LlmUsageMonitor.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LlmUsageMonitor.Controllers;

[ApiController]
[Route("api/sessions")]
[Authorize(Policy = AdminPolicy.Name)]
public sealed class AiSessionsController(IAiSessionService sessions) : ControllerBase
{
	/// <summary>
	///     The AI sessions of the workstations: their state, when they were opened and what they used.
	/// </summary>
	[HttpGet(Name = "GetAiSessions")]
	[ProducesResponseType<AiSessionReport>(StatusCodes.Status200OK)]
	public Task<AiSessionReport> Get(CancellationToken cancellationToken)
	{
		return sessions.Get(cancellationToken);
	}

	/// <summary>
	///     Stores the sessions of a workstation; those it had open and no longer sends are closed, for the providers it lists.
	/// </summary>
	[HttpPost(Name = "UploadAiSessions")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
	public async Task<ActionResult> Upload(AiSessionUpload upload, CancellationToken cancellationToken)
	{
		return (await sessions.Upload(upload, cancellationToken)).ToActionResult();
	}
}
