using FluentResults;
using Qlarissa.Domain;

namespace Qlarissa.Application.Interfaces;

public interface IDataCorrectionManager
{
    Task<Result> CreateSecurityDataCorrectionRequestAsync(Domain.Securities.DataCorrection.SecurityDataCorrectionRequest request);

    Task<Result> DeleteSecurityDataCorrectionRequestAsync(int requestId);

    // Returns only the current user's requests.
    Task<Result<IEnumerable<Domain.Securities.DataCorrection.SecurityDataCorrectionRequest>>> GetSecurityDataCorrectionRequestsOfCurrentUserAsync(QlarissaUser user, CancellationToken cancellationToken);

    // Gets all pending requests for review by an authorized user.
    Task<Result<IEnumerable<Domain.Securities.DataCorrection.SecurityDataCorrectionRequest>>> GetPendingSecurityDataCorrectionRequestsAsync(CancellationToken cancellationToken);

    Task<Result> ApproveOrRejectDataCorrectionRequestAsync(int requestId, bool approve);
}
