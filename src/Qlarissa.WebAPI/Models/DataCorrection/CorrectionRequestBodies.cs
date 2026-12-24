using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using FluentResults;
using Qlarissa.Application.Interfaces;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.WebAPI.Models.Security.MarketData;

namespace Qlarissa.WebAPI.Models.DataCorrection;

/// <summary>The values of the "kind" discriminator. They match how <see cref="CorrectionDataKind"/> is written by this API.</summary>
public static class CorrectionKindNames
{
    public const string PropertyName = "kind";
    public const string DailyPrice = "dailyPrice";
    public const string DividendPayout = "dividendPayout";
    public const string Split = "split";
}

/// <summary>
/// The body of DataCorrection/Create: opens a request about one data point of a security. The "kind" property selects the
/// market data type and the shape of "proposedData".
/// </summary>
/// <remarks>
/// The disputed data point is identified by security, kind and date. For an update or deletion, dataPointDate is the date
/// of the stored data point; the server looks it up and copies it as the original. Proposed data may have another date,
/// for example to correct the date of a split. For an addition (a missing data point, for example a missing split whose
/// date the user chose), dataPointDate must equal the date of the proposed data point; later revisions may still change
/// it. proposedData must be omitted or null for a deletion.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = CorrectionKindNames.PropertyName)]
[JsonDerivedType(typeof(NewDailyPriceCorrectionRequest), CorrectionKindNames.DailyPrice)]
[JsonDerivedType(typeof(NewDividendPayoutCorrectionRequest), CorrectionKindNames.DividendPayout)]
[JsonDerivedType(typeof(NewSplitCorrectionRequest), CorrectionKindNames.Split)]
public class NewCorrectionRequest : IValidatableObject
{
    [Range(1, int.MaxValue)]
    public int SecurityId { get; set; }

    [Required]
    public DateOnly? DataPointDate { get; set; }

    [Required]
    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionOperation>))]
    public CorrectionOperation? Operation { get; set; }

    /// <summary>Why the data is wrong; becomes the first message of the request. Required.</summary>
    public string? Explanation { get; set; }

    /// <summary>
    /// False only for this base type. System.Text.Json creates it when the body has no "kind" discriminator; every type for
    /// a known kind overrides this with true.
    /// </summary>
    protected virtual bool HasKnownKind => false;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!HasKnownKind)
            yield return new ValidationResult("A correction request requires a valid kind.", [CorrectionKindNames.PropertyName]);
    }

    /// <summary>Opens the request with the typed proposed data. Only called after the model passed validation.</summary>
    public virtual Task<Result<SecurityDataCorrectionRequest>> CreateAsync(
        IDataCorrectionManager manager, string userId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A correction request requires a valid kind.");
}

public abstract class NewCorrectionRequest<TModel, TData> : NewCorrectionRequest
    where TModel : class, IMarketDataModel<TModel, TData>
    where TData : class
{
    public TModel? ProposedData { get; set; }

    protected override bool HasKnownKind => true;

    public override Task<Result<SecurityDataCorrectionRequest>> CreateAsync(
        IDataCorrectionManager manager, string userId, CancellationToken cancellationToken) =>
        manager.CreateAsync(
            userId,
            SecurityId,
            DataPointDate!.Value,
            Operation!.Value,
            ProposedData?.ToDomain(),
            Explanation ?? string.Empty,
            cancellationToken);
}

public sealed class NewDailyPriceCorrectionRequest : NewCorrectionRequest<DailyPrice, Domain.Securities.MarketData.DailyPrice>;

public sealed class NewDividendPayoutCorrectionRequest : NewCorrectionRequest<CorrectionDividendPayout, Domain.Securities.MarketData.DividendPayout>;

public sealed class NewSplitCorrectionRequest : NewCorrectionRequest<CorrectionSplit, Domain.Securities.MarketData.Split>;

/// <summary>
/// The body of DataCorrection/AddRevision: a new version of the suggested fix. The "kind" must match the request's kind,
/// and proposed data may have another date than the disputed data point. proposedData must be omitted or null for a deletion.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = CorrectionKindNames.PropertyName)]
[JsonDerivedType(typeof(DailyPriceRevisionProposal), CorrectionKindNames.DailyPrice)]
[JsonDerivedType(typeof(DividendPayoutRevisionProposal), CorrectionKindNames.DividendPayout)]
[JsonDerivedType(typeof(SplitRevisionProposal), CorrectionKindNames.Split)]
public class CorrectionRevisionProposal : IValidatableObject
{
    [Required]
    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionOperation>))]
    public CorrectionOperation? Operation { get; set; }

    /// <summary>False only for this base type, which System.Text.Json creates when the body has no "kind" discriminator.</summary>
    protected virtual bool HasKnownKind => false;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!HasKnownKind)
            yield return new ValidationResult("A revision requires a valid kind.", [CorrectionKindNames.PropertyName]);
    }

    /// <summary>Adds the revision with the typed proposed data. Only called after the model passed validation.</summary>
    public virtual Task<Result> AddToAsync(
        IDataCorrectionManager manager, int requestId, string userId, bool isReviewer, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A revision requires a valid kind.");
}

public abstract class CorrectionRevisionProposal<TModel, TData> : CorrectionRevisionProposal
    where TModel : class, IMarketDataModel<TModel, TData>
    where TData : class
{
    public TModel? ProposedData { get; set; }

    protected override bool HasKnownKind => true;

    public override async Task<Result> AddToAsync(
        IDataCorrectionManager manager, int requestId, string userId, bool isReviewer, CancellationToken cancellationToken)
    {
        var result = await manager.AddRevisionAsync(
            requestId, userId, isReviewer, Operation!.Value, ProposedData?.ToDomain(), cancellationToken);
        return result.ToResult();
    }
}

public sealed class DailyPriceRevisionProposal : CorrectionRevisionProposal<DailyPrice, Domain.Securities.MarketData.DailyPrice>;

public sealed class DividendPayoutRevisionProposal : CorrectionRevisionProposal<CorrectionDividendPayout, Domain.Securities.MarketData.DividendPayout>;

public sealed class SplitRevisionProposal : CorrectionRevisionProposal<CorrectionSplit, Domain.Securities.MarketData.Split>;

/// <summary>
/// A message text: a new message (AddMessage), the optional closing message (Withdraw), or the required reason (Reject).
/// Whether it may be empty and how long it may be is checked by the server (see maxMessageLength in the details).
/// </summary>
public sealed class CorrectionMessageBody
{
    public string? Text { get; set; }
}

/// <summary>The body of DataCorrection/Approve: the approved revision and an optional closing message.</summary>
public sealed class ApproveCorrectionBody
{
    [Range(1, int.MaxValue)]
    public int RevisionNumber { get; set; }

    public string? Text { get; set; }
}
