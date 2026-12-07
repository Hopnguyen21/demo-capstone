using SmartFarm.Application.Features.Users;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Application.Common.Interfaces;

public interface IUserService
{
    Task<IReadOnlyList<UserDetailView>> ListTenantUsersAsync(Guid ownerUserId, UserRole? role, CancellationToken cancellationToken);
    Task<UserDetailView> GetTenantUserAsync(Guid ownerUserId, Guid userId, CancellationToken cancellationToken);
    Task<UserDetailView> GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<ZoneAccessView> ReplaceZoneAccessAsync(Guid ownerUserId, Guid farmerUserId, ReplaceZoneAccessCommand command, CancellationToken cancellationToken);
    Task<UserDetailView> UpdateCurrentUserProfileAsync(Guid userId, UpdateUserProfileCommand command, CancellationToken cancellationToken);
    Task ChangePasswordAsync(Guid userId, ChangePasswordCommand command, CancellationToken cancellationToken);
    Task<UserDetailView> CreateUserAsync(Guid callerUserId, CreateUserCommand command, CancellationToken cancellationToken);
    Task<UserDetailView> UpdateUserAsync(Guid callerUserId, Guid targetUserId, UpdateUserCommand command, CancellationToken cancellationToken);
    Task<UserDetailView> ToggleUserStatusAsync(Guid callerUserId, Guid targetUserId, CancellationToken cancellationToken);
    Task ResetUserPasswordAsync(Guid callerUserId, Guid targetUserId, ResetUserPasswordCommand command, CancellationToken cancellationToken);
    Task SetUserEnabledAsync(Guid callerUserId, Guid targetUserId, bool enabled, string reason, CancellationToken cancellationToken);
}
