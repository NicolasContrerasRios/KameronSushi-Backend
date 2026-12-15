using KameronSushi.Application.Pos;
namespace KameronSushi.Application.Abstractions;

public interface IPreparationRequestStore
{
    Task<PreparationRequest> CreatePreparationRequestAsync(CreateCustomerOrder request, long customerId, CancellationToken token);
    Task<PreparationRequest?> GetPreparationRequestAsync(Guid id, long customerId, CancellationToken token);
    Task<IReadOnlyList<PreparationRequest>> GetPreparationRequestsAsync(CancellationToken token);
    Task<PreparationRequest?> AnswerPreparationRequestAsync(Guid id, AnswerPreparationRequest answer, long userId, CancellationToken token);
    Task<PreparationRequest?> DecidePreparationRequestAsync(Guid id, DecidePreparationRequest decision, long customerId, CancellationToken token);
}
