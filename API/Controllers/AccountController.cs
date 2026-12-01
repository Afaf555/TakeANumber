using System.Security.Cryptography;
using System.Text;
using API.Data;
using API.DTOs;
using API.Entities;
using API.Entities.Enums;
using API.Extensions;
using API.Interfaces;
using API.Services;
using API.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace API.Controllers;

public class AccountController(AppDbContext context, ITokenService tokenService, ActivityLogger logger, IHubContext<QueueHub> hubContext, ICounterRepository counterRepository) : BaseApiController
{
    [HttpPost("login")]
    public async Task<ActionResult<UserDto>> Login(LoginDto dto)
    {
        var user = await context.Users
            .SingleOrDefaultAsync(x => x.Username == dto.Username.ToLower());

        const string invalidCredentials = "Invalid username or password";

        if (user == null)
        {

            using var dummy = new HMACSHA512();
            dummy.ComputeHash(Encoding.UTF8.GetBytes(dto.Password));
            return Unauthorized(invalidCredentials);
        }

        using var hmac = new HMACSHA512(user.PasswordSalt);
        var computedHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(dto.Password));

        if (!CryptographicOperations.FixedTimeEquals(computedHash, user.PasswordHash))
            return Unauthorized(invalidCredentials);

        if (user.Role == Role.Employee)
        {
            if (await context.IsOnLeaveTodayAsync(user.Id))
                return StatusCode(StatusCodes.Status403Forbidden, "You are on approved leave today and can't log in");

            var wasOnBreak = user.IsOnBreak;
            user.IsOnBreak = false;
            var staleBreaks = await context.EmployeeSessions
                .Where(s => s.UserId == user.Id && s.BreakStartedAt != null && s.BreakEndedAt == null)
                .ToListAsync();
            foreach (var b in staleBreaks) b.BreakEndedAt = DateTime.UtcNow;


            string? counterName = null;
            string? services = null;

            if (user.CounterId != null)
            {
                counterName = await context.Counters
                    .Where(c => c.Id == user.CounterId)
                    .Select(c => c.Name)
                    .FirstOrDefaultAsync();

                var serviceIds = await context.CounterServices
                    .Where(cs => cs.CounterId == user.CounterId)
                    .Select(cs => cs.ServiceId)
                    .ToListAsync();

                var names = await context.Services
                    .Where(s => serviceIds.Contains(s.Id))
                    .Select(s => s.Code + " - " + s.Name)
                    .ToListAsync();

                services = names.Count > 0 ? string.Join(", ", names) : null;
            }
            var now = DateTime.UtcNow;
            var openSessions = await context.EmployeeSessions
            .Where(s => s.UserId == user.Id && s.BreakStartedAt == null && s.LogoutAt == null).ToListAsync();
            foreach (var s in openSessions)
            {
                s.LogoutAt = await SessionEnd.ForOpenSessionAsync(context, s, now);
            }
            context.EmployeeSessions.Add(new EmployeeSession
            {
                UserId = user.Id,
                CounterId = user.CounterId,
                CounterName = counterName,
                Services = services
            });
            await context.SaveChangesAsync();

            if (wasOnBreak)
                await hubContext.Clients.All.SendAsync("CountersUpdated",
                    await counterRepository.GetActiveCountersAsync());

            await logger.LogAsync(LogActions.EmployeeLogin, "Employee", user.Id,
                $"counter: {counterName ?? "none"}; services: {services ?? "none"}",
                actorId: user.Id, actorName: user.Username);
        }
        return ToDto(user);
    }
    [Authorize]
    [HttpPut("password")]
    public async Task<ActionResult> ChangePassword(ChangePasswordDto dto)
    {
        var user = await context.Users.FindAsync(User.GetUserId());
        if (user == null) return Unauthorized();
        using (var check = new HMACSHA512(user.PasswordSalt))
        {
            var currentHash = check.ComputeHash(Encoding.UTF8.GetBytes(dto.CurrentPassword));
            if (!CryptographicOperations.FixedTimeEquals(currentHash, user.PasswordHash))
                return BadRequest("Current password is incorrect");
        }
        var validationError = CredentialRules.ValidatePassword(dto.NewPassword);
        if (validationError != null) return BadRequest(validationError);
        if (dto.NewPassword == dto.CurrentPassword)
            return BadRequest("New password must be different from the current one");

        using var hmac = new HMACSHA512();
        user.PasswordHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(dto.NewPassword));
        user.PasswordSalt = hmac.Key;
        await context.SaveChangesAsync();
        await logger.LogAsync(LogActions.PasswordChanged, user.Role.ToString(), user.Id, user.Username);
        return NoContent();

    }

    private UserDto ToDto(User user) => new()
    {
        Id = user.Id,
        Username = user.Username,
        Role = user.Role.ToString(),
        Token = tokenService.CreateToken(user)
    };

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        var userId = User.GetUserId();
        var session = await context.EmployeeSessions
            .Where(s => s.UserId == userId && s.LogoutAt == null && s.BreakStartedAt == null)
            .OrderByDescending(s => s.LoginAt)
            .FirstOrDefaultAsync();

        if (session != null)
        {
            session.LogoutAt = DateTime.UtcNow;
            await context.SaveChangesAsync();

            var user = await context.Users.FindAsync(userId);
            await logger.LogAsync(LogActions.EmployeeLogout, "Employee", userId,
                $"counter: {session.CounterName ?? "none"}",
                actorId: userId, actorName: user!.Username);
        }
        return NoContent();
    }
}