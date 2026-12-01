using BakeTrack.Models;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;

namespace BakeTrack.Services;

/// <summary>
/// Restricts ingredient waste recording to active Admin users.
/// StockService saves the stock deduction and transaction together.
/// </summary>
public class WasteService
{
    private readonly StockService _stockService;
    private readonly AuthenticationStateProvider _authenticationStateProvider;
    private readonly UserManager<ApplicationUser> _userManager;

    public WasteService(
        StockService stockService,
        AuthenticationStateProvider authenticationStateProvider,
        UserManager<ApplicationUser> userManager)
    {
        _stockService = stockService;
        _authenticationStateProvider = authenticationStateProvider;
        _userManager = userManager;
    }

    public async Task<OperationResult> RecordAsync(
        int ingredientId,
        decimal quantity,
        CancellationToken cancellationToken = default)
    {
        var state =
            await _authenticationStateProvider.GetAuthenticationStateAsync();

        if (state.User.Identity?.IsAuthenticated != true)
        {
            return new OperationResult(false, "Please sign in as an Admin.");
        }

        var user = await _userManager.GetUserAsync(state.User);

        if (user is null ||
            !user.IsActive ||
            !await _userManager.IsInRoleAsync(user, AppRoles.Admin))
        {
            return new OperationResult(
                false, "Only active Admin users can record waste.");
        }

        return await _stockService.RecordWasteAsync(
            ingredientId,
            quantity,
            user.Id,
            cancellationToken);
    }
}