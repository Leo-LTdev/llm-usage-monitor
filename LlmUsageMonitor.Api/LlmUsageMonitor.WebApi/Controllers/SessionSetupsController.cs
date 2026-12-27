using Elyspio.Utils.Results.AspNetCore;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Services;
using LlmUsageMonitor.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LlmUsageMonitor.Controllers;

[ApiController]
[Route("api/session-setups")]
[Authorize(Policy = AdminPolicy.Name)]
public sealed class SessionSetupsController(ISessionSetupService setups) : ControllerBase
{
	/// <summary>
	///     What the new AI sessions of each workstation start with, and the change waiting for its user.
	/// </summary>
	[HttpGet(Name = "GetSessionSetups")]
	[ProducesResponseType<IReadOnlyList<WorkstationSetup>>(StatusCodes.Status200OK)]
	public Task<IReadOnlyList<WorkstationSetup>> Get(CancellationToken cancellationToken)
	{
		return setups.Get(cancellationToken);
	}

	/// <summary>
	///     Stores what a workstation uses and returns the change to show to its user.
	/// </summary>
	[HttpPost(Name = "UploadSessionSetup")]
	[ProducesResponseType<WorkstationSetup>(StatusCodes.Status200OK)]
	[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
	public async Task<ActionResult<WorkstationSetup>> Upload(SessionSetupUpload upload, CancellationToken cancellationToken)
	{
		return (await setups.Upload(upload, cancellationToken)).ToActionResult();
	}

	/// <summary>
	///     Proposes a change: the workstation applies it once its user accepts it there.
	/// </summary>
	[HttpPut("{machineId}", Name = "ProposeSessionSetup")]
	[ProducesResponseType<WorkstationSetup>(StatusCodes.Status200OK)]
	[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
	public async Task<ActionResult<WorkstationSetup>> Propose(string machineId, SessionSetup setup, CancellationToken cancellationToken)
	{
		return (await setups.Propose(machineId, setup, cancellationToken)).ToActionResult();
	}
}
