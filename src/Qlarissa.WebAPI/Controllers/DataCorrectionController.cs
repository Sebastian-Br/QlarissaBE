using FluentResults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Settings;
using Qlarissa.Domain;
using Qlarissa.WebAPI.Authentication;
using Qlarissa.WebAPI.Models.DataCorrection;

namespace Qlarissa.WebAPI.Controllers;

/// <summary>
/// Data correction requests for securities: users report incorrect, missing or superfluous market data, discuss it and
/// suggest fixes; reviewers decide. Approving does not change the market data yet.
/// </summary>
/// <remarks>
/// Failures are ProblemDetails: 400 for invalid input (including too long or empty messages), 403 when the user may not do
/// this (for example a non-reviewer approving, or someone other than the requester withdrawing), 404 for an unknown request
/// or security, and 409 when the request is already closed or someone else changed it in the meantime (reload and retry).
/// </remarks>
[ApiController]
[Route("api/[controller]/[action]")]
[Authorize]
public sealed class DataCorrectionController(
    IQlarissaUserManager userManager,
    IDataCorrectionManager dataCorrectionManager,
    DataCorrectionOptions dataCorrectionOptions) : ControllerBase
{
    private readonly IQlarissaUserManager _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    private readonly IDataCorrectionManager _manager = dataCorrectionManager ?? throw new ArgumentNullException(nameof(dataCorrectionManager));
    private readonly DataCorrectionOptions _options = dataCorrectionOptions ?? throw new ArgumentNullException(nameof(dataCorrectionOptions));

    private bool IsReviewer => User.IsInRole(QlarissaRoles.Reviewer);

    /// <summary>All requests, most recently active first.</summary>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<CorrectionRequestSummary>>> List(CancellationToken cancellationToken)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);

        var summaries = await _manager.GetSummariesAsync(user.Value.Id, cancellationToken);
        return summaries.Select(summary => CorrectionRequestSummary.FromApplicationModel(summary, user.Value.Id)).ToArray();
    }

    [HttpGet]
    public async Task<ActionResult<CorrectionRequestDetail>> Get([FromQuery(Name = "id")] int id, CancellationToken cancellationToken)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);

        var details = await _manager.GetDetailsAsync(id, user.Value.Id, IsReviewer, cancellationToken);
        if (details.IsFailed)
            return this.ToProblem(details);
        return CorrectionRequestDetail.FromApplicationModel(details.Value, user.Value.Id, _options.MaxMessageLength);
    }

    /// <summary>The configured limits, for example the maximum message length shown by the counter when opening a request.</summary>
    [HttpGet]
    public ActionResult<CorrectionSettings> Settings() => new CorrectionSettings { MaxMessageLength = _options.MaxMessageLength };

    /// <summary>When the request last changed. Cheap to poll; reload the details only when the value changed.</summary>
    [HttpGet]
    public async Task<ActionResult<CorrectionActivityStamp>> ActivityStamp([FromQuery(Name = "id")] int id, CancellationToken cancellationToken)
    {
        var lastActivityAt = await _manager.GetLastActivityAtAsync(id, cancellationToken);
        if (lastActivityAt.IsFailed)
            return this.ToProblem(lastActivityAt);
        return new CorrectionActivityStamp { LastActivityAt = lastActivityAt.Value };
    }

    /// <summary>
    /// What the update badge counts: the caller's own requests that someone else changed since the caller last viewed them,
    /// and, for reviewers, pending requests of other users the reviewer has never viewed.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<CorrectionUpdateSummary>> UpdateSummary(CancellationToken cancellationToken)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);

        var summary = await _manager.GetUpdateSummaryAsync(user.Value.Id, IsReviewer, cancellationToken);
        return CorrectionUpdateSummary.FromApplicationModel(summary);
    }

    /// <summary>A cheap fingerprint of the request list (count and latest activity). Poll it and offer a refresh when it changed.</summary>
    [HttpGet]
    public async Task<ActionResult<CorrectionListStamp>> ListStamp(CancellationToken cancellationToken)
    {
        var stamp = await _manager.GetListStampAsync(cancellationToken);
        return new CorrectionListStamp { RequestCount = stamp.RequestCount, LastActivityAt = stamp.LastActivityAt };
    }

    [HttpPost]
    public async Task<ActionResult<CreatedCorrectionRequest>> Create([FromBody] NewCorrectionRequest newRequest, CancellationToken cancellationToken)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);

        var created = await newRequest.CreateAsync(_manager, user.Value.Id, cancellationToken);
        if (created.IsFailed)
            return this.ToProblem(created);
        return new CreatedCorrectionRequest { Id = created.Value.Id };
    }

    /// <summary>Posts a message. Any user may post while the request is pending.</summary>
    [HttpPost]
    public Task<IActionResult> AddMessage([FromQuery(Name = "id")] int id, [FromBody] CorrectionMessageBody message, CancellationToken cancellationToken) =>
        ExecuteAsync(async userId => (await _manager.AddMessageAsync(id, userId, message.Text ?? string.Empty, cancellationToken)).ToResult());

    /// <summary>Suggests a new version of the fix. Only the requester or a reviewer may do this.</summary>
    [HttpPost]
    public Task<IActionResult> AddRevision([FromQuery(Name = "id")] int id, [FromBody] CorrectionRevisionProposal revision, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => revision.AddToAsync(_manager, id, userId, IsReviewer, cancellationToken));

    /// <summary>Withdraws the request. Only the requester may do this; the body with a closing message is optional.</summary>
    [HttpPost]
    public Task<IActionResult> Withdraw(
        [FromQuery(Name = "id")] int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CorrectionMessageBody? message,
        CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.WithdrawAsync(id, userId, message?.Text, cancellationToken));

    /// <summary>Upvotes the request. Anyone but the requester may upvote a pending request once.</summary>
    [HttpPost]
    public Task<IActionResult> Upvote([FromQuery(Name = "id")] int id, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.AddUpvoteAsync(id, userId, cancellationToken));

    [HttpPost]
    public Task<IActionResult> RemoveUpvote([FromQuery(Name = "id")] int id, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.RemoveUpvoteAsync(id, userId, cancellationToken));

    /// <summary>Records that the current user viewed the request now; clears its "has updates" state for the requester.</summary>
    [HttpPost]
    public Task<IActionResult> MarkSeen([FromQuery(Name = "id")] int id, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.MarkSeenAsync(id, userId, cancellationToken));

    [HttpPost]
    [Authorize(Policy = QlarissaAuthorizationPolicies.Reviewer)]
    public Task<IActionResult> SetFixCandidate(
        [FromQuery(Name = "id")] int id,
        [FromQuery(Name = "revisionNumber")] int revisionNumber,
        CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.SetFixCandidateAsync(id, userId, IsReviewer, revisionNumber, cancellationToken));

    [HttpPost]
    [Authorize(Policy = QlarissaAuthorizationPolicies.Reviewer)]
    public Task<IActionResult> ClearFixCandidate([FromQuery(Name = "id")] int id, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.ClearFixCandidateAsync(id, userId, IsReviewer, cancellationToken));

    /// <summary>
    /// Approves the request with the chosen revision. The status becomes "approved" for a revision by the requester and
    /// "approvedWithChanges" otherwise.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = QlarissaAuthorizationPolicies.Reviewer)]
    public Task<IActionResult> Approve([FromQuery(Name = "id")] int id, [FromBody] ApproveCorrectionBody approval, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.ApproveAsync(id, userId, IsReviewer, approval.RevisionNumber, approval.Text, cancellationToken));

    /// <summary>Rejects the request. The reason (the body's text) is required and is added to the message trail.</summary>
    [HttpPost]
    [Authorize(Policy = QlarissaAuthorizationPolicies.Reviewer)]
    public Task<IActionResult> Reject([FromQuery(Name = "id")] int id, [FromBody] CorrectionMessageBody reason, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _manager.RejectAsync(id, userId, IsReviewer, reason.Text ?? string.Empty, cancellationToken));

    /// <summary>Runs an operation for the current user and answers 200 without a body, or a problem if it failed.</summary>
    private async Task<IActionResult> ExecuteAsync(Func<string, Task<Result>> operation)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);

        var result = await operation(user.Value.Id);
        return result.IsSuccess ? Ok() : this.ToProblem(result);
    }
}
