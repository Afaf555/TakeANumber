using API.Data;
using API.DTOs;
using API.Entities;
using API.Entities.Enums;
using API.Extensions;
using API.Interfaces;
using API.Services;
using API.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace API.Controllers
{
    [Authorize(Roles = "Employee")]
    public class EmployeeController(
    AppDbContext context,
    IEmployeeRepository employeeRepository,
    ICounterRepository counterRepository,
    IHubContext<QueueHub> hubContext, ActivityLogger logger) : BaseApiController
    {
        [HttpGet("current")]
        public async Task<ActionResult<EmployeeTicketsDto>> GetCurrentTicket()
        {
            var counterId = await employeeRepository.GetCounterIdAsync(User.GetUserId());
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");

            var current = await employeeRepository.GetCurrentTicketAsync(counterId.Value);
            if (current == null) return NoContent();

            return await employeeRepository.GetTicketDtoAsync(current.Id);
        }

        [HttpGet("overview")]
        public async Task<ActionResult<EmployeeOverviewDto>> GetOverview()
        {
            var userId = User.GetUserId();
            var counterId = await employeeRepository.GetCounterIdAsync(userId);
            var today = LocalTime.TodayStartUtc();
            var dto = new EmployeeOverviewDto();
            if (counterId == null) return dto;

            dto.CounterName = await context.Counters
                .Where(c => c.Id == counterId)
                .Select(c => c.Name)
                .FirstOrDefaultAsync();

            var waiting = await context.Tickets
                .Where(t => t.Status == TicketStatus.InQueue && t.CreatedAt >= today
                    && context.CounterServices.Any(cs => cs.CounterId == counterId && cs.ServiceId == t.ServiceId))
                .OrderBy(t => t.Id)
                .Select(t => new { t.Number, ServiceCode = t.Service.Code, ServiceName = t.Service.Name, t.CreatedAt })
                .ToListAsync();
            dto.Waiting = waiting
                .Select(t => new WaitingTicketDto
                {
                    Code = TicketCode.Format(t.ServiceCode, t.Number),
                    ServiceName = t.ServiceName,
                    CreatedAt = t.CreatedAt
                })
                .ToList();

            var handled = await context.Tickets
                .Where(t => t.EmployeeId == userId && t.StartedAt >= today
                    && (t.Status == TicketStatus.Finished || t.Status == TicketStatus.NoShow))
                .Select(t => new { t.Status, t.StartedAt, t.FinishedAt })
                .ToListAsync();
            var finished = handled.Where(t => t.Status == TicketStatus.Finished && t.FinishedAt != null).ToList();
            dto.ServedToday = finished.Count;
            dto.NoShowsToday = handled.Count(t => t.Status == TicketStatus.NoShow);
            dto.AvgServiceMinutes = finished.Count == 0 ? 0
                : Math.Round(finished.Average(t => (t.FinishedAt!.Value - t.StartedAt!.Value).TotalMinutes), 1);
            return dto;
        }

        [HttpGet("status")]
        public async Task<ActionResult> GetStatus()
        {
            var userId = User.GetUserId();
            var onBreak = await context.Users
                .Where(u => u.Id == userId)
                .Select(u => u.IsOnBreak)
                .SingleAsync();
            return Ok(new { isOnBreak = onBreak });
        }

        [HttpPost("call-next")]
        public async Task<ActionResult<EmployeeTicketsDto>> CallNext()
        {
            var userId = User.GetUserId();
            var counterId = await employeeRepository.GetCounterIdAsync(userId);
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");

            if (await context.Users.AnyAsync(u => u.Id == userId && u.IsOnBreak))
                return BadRequest("You are on break");

            if (await context.IsOnLeaveTodayAsync(userId))
                return BadRequest("You are on approved leave today");

            var active = await employeeRepository.IsCounterActiveAsync(counterId.Value);
            if (!active) return BadRequest("Counter is not active");

            var result = await employeeRepository.RetryOnFailureAsync<(ActionResult? Error, int TicketId)>(async () =>
            {
                await using var transaction = await employeeRepository.BeginTransactionAsync();

                await employeeRepository.LockCounterAsync(counterId.Value);

                if (await employeeRepository.GetCurrentTicketAsync(counterId.Value) != null)
                    return (BadRequest("Finish the current ticket first"), 0);

                var next = await employeeRepository.TakeNextTicketAsync(counterId.Value);
                if (next == null) return (NotFound("No tickets in queue"), 0);

                next.Status = TicketStatus.InProgress;
                next.StartedAt = DateTime.UtcNow;
                next.CounterId = counterId.Value;
                next.EmployeeId = userId;

                try
                {
                    if (!await employeeRepository.SaveAllAsync())
                        return (BadRequest("Problem calling next ticket"), 0);
                }
                catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
                {
                   
                    return (BadRequest("Finish the current ticket first"), 0);
                }

                await transaction.CommitAsync();
                return (null, next.Id);
            });

            if (result.Error != null) return result.Error;

            var counters = await counterRepository.GetActiveCountersAsync();
            await hubContext.Clients.All.SendAsync("CountersUpdated", counters);
            await hubContext.Clients.All.SendAsync("QueuesUpdated", await counterRepository.GetServiceQueuesAsync());

            var ticket = await employeeRepository.GetTicketDtoAsync(result.TicketId);
            if (ticket == null) return NotFound();

            await logger.LogAsync(LogActions.TicketCalled, "Ticket", result.TicketId,
                $"{ticket.Code}, counter {counterId}");
            return ticket;
        }

        [HttpPost("finish")]
        public async Task<ActionResult<EmployeeTicketsDto>> FinishCurrent()
        {
            var counterId = await employeeRepository.GetCounterIdAsync(User.GetUserId());
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");

            var current = await employeeRepository.GetCurrentTicketAsync(counterId.Value);
            if (current == null) return BadRequest("No ticket in progress");

            current.Status = TicketStatus.Finished;
            current.FinishedAt = DateTime.UtcNow;

            if (await employeeRepository.SaveAllAsync())
            {
                var counters = await counterRepository.GetActiveCountersAsync();
                await hubContext.Clients.All.SendAsync("CountersUpdated", counters);
                await hubContext.Clients.All.SendAsync("QueuesUpdated", await counterRepository.GetServiceQueuesAsync());
                var ticket = await employeeRepository.GetTicketDtoAsync(current.Id);
                if (ticket == null) return NotFound();

                await logger.LogAsync(LogActions.TicketFinished, "Ticket", current.Id, ticket.Code);
                return ticket;
            }

            return BadRequest("Problem finishing ticket");
        }

        [HttpPost("no-show")]
        public async Task<ActionResult<EmployeeTicketsDto>> MarkNoShow()
        {
            var counterId = await employeeRepository.GetCounterIdAsync(User.GetUserId());
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");
            var current = await employeeRepository.GetCurrentTicketAsync(counterId.Value);
            if (current == null) return BadRequest("No ticket in progress");

            current.Status = TicketStatus.NoShow;
            current.FinishedAt = DateTime.UtcNow;

            if (await employeeRepository.SaveAllAsync())
            {
                var counters = await counterRepository.GetActiveCountersAsync();
                await hubContext.Clients.All.SendAsync("CountersUpdated", counters);
                await hubContext.Clients.All.SendAsync("QueuesUpdated", await counterRepository.GetServiceQueuesAsync());

                var ticket = await employeeRepository.GetTicketDtoAsync(current.Id);
                if (ticket == null) return NotFound();

                await logger.LogAsync(LogActions.TicketNoShow, "Ticket", current.Id, ticket.Code);
                return ticket;
            }
            return BadRequest("Problem marking ticket no-show");
        }

        [HttpPost("recall")]
        public async Task<ActionResult> Recall()
        {
            var counterId = await employeeRepository.GetCounterIdAsync(User.GetUserId());
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");
            var current = await employeeRepository.GetCurrentTicketAsync(counterId.Value);
            if (current == null) return BadRequest("No ticket in progress");

            var ticket = await employeeRepository.GetTicketDtoAsync(current.Id);
            if (ticket == null) return NotFound();
            var counter = await context.Counters.FindAsync(counterId.Value);

            await hubContext.Clients.All.SendAsync("TicketRecalled", new
            {
                CounterId = counterId.Value,
                Code = ticket.Code,
                CounterName = counter?.Name
            });

            await logger.LogAsync(LogActions.TicketRecalled, "Ticket", current.Id,
                $"{ticket.Code}, counter {counterId}");
            return NoContent();
        }

        [HttpPost("transfer")]
        public async Task<ActionResult> Transfer(TransferTicketDto dto)
        {
            var counterId = await employeeRepository.GetCounterIdAsync(User.GetUserId());
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");
            var current = await employeeRepository.GetCurrentTicketAsync(counterId.Value);
            if (current == null) return BadRequest("No ticket in progress");

            if (!await context.Services.AnyAsync(s => s.Id == dto.ServiceId && s.IsActive))
                return BadRequest("Service does not exist");
            if (current.ServiceId == dto.ServiceId)
                return BadRequest("Ticket is already for this service");

            var from = await employeeRepository.GetTicketDtoAsync(current.Id);

            current.ServiceId = dto.ServiceId;
            current.Status = TicketStatus.InQueue;
            current.StartedAt = null;
            current.CounterId = null;
            current.EmployeeId = null;

            if (!await employeeRepository.SaveAllAsync())
                return BadRequest("Problem transferring ticket");

            var to = await employeeRepository.GetTicketDtoAsync(current.Id);

            await hubContext.Clients.All.SendAsync("CountersUpdated", await counterRepository.GetActiveCountersAsync());
            await hubContext.Clients.All.SendAsync("QueuesUpdated", await counterRepository.GetServiceQueuesAsync());

            await logger.LogAsync(LogActions.TicketTransferred, "Ticket", current.Id,
                $"{from?.Code} -> {to?.Code}, counter {counterId}");
            return NoContent();
        }

        [HttpPost("break/start")]
        public async Task<ActionResult> StartBreak()
        {
            var userId = User.GetUserId();
            var counterId = await employeeRepository.GetCounterIdAsync(userId);
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");

            if (await employeeRepository.GetCurrentTicketAsync(counterId.Value) != null)
                return BadRequest("Finish the current ticket first");

            var user = await context.Users.FindAsync(userId);
            if (user == null) return NotFound();
            if (user.IsOnBreak) return BadRequest("Already on break");

            var session = await OpenSessionAsync(userId);
            if (session == null) return BadRequest("No open session");

            user.IsOnBreak = true;
            context.EmployeeSessions.Add(new EmployeeSession
            {
                UserId = userId,
                LoginAt = session.LoginAt,
                CounterId = session.CounterId,
                CounterName = session.CounterName,
                Services = session.Services,
                BreakStartedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();

            await logger.LogAsync(LogActions.BreakStarted, "Counter", counterId.Value, $"counter {counterId}");
            await hubContext.Clients.All.SendAsync("CountersUpdated", await counterRepository.GetActiveCountersAsync());
            return NoContent();
        }

        [HttpPost("break/end")]
        public async Task<ActionResult> EndBreak()
        {
            var userId = User.GetUserId();
            var counterId = await employeeRepository.GetCounterIdAsync(userId);
            if (counterId == null) return BadRequest("Employee is not assigned to a counter");

            var user = await context.Users.FindAsync(userId);
            if (user == null) return NotFound();
            if (!user.IsOnBreak) return BadRequest("Not on break");

            var now = DateTime.UtcNow;
            var minutes = 0.0;

            var brk = await context.EmployeeSessions
                .Where(s => s.UserId == userId && s.BreakStartedAt != null && s.BreakEndedAt == null)
                .OrderByDescending(s => s.BreakStartedAt)
                .FirstOrDefaultAsync();
            if (brk != null)
            {
                brk.BreakEndedAt = now;
                minutes = (now - brk.BreakStartedAt!.Value).TotalMinutes;
            }

            user.IsOnBreak = false;
            await context.SaveChangesAsync();

            await logger.LogAsync(LogActions.BreakEnded, "Counter", counterId.Value,
                $"counter {counterId}, {minutes:0.#} min");
            await hubContext.Clients.All.SendAsync("CountersUpdated", await counterRepository.GetActiveCountersAsync());
            return NoContent();
        }

        private Task<EmployeeSession?> OpenSessionAsync(int userId) =>
            context.EmployeeSessions
                .Where(s => s.UserId == userId && s.LogoutAt == null && s.BreakStartedAt == null)
                .OrderByDescending(s => s.LoginAt)
                .FirstOrDefaultAsync();
    }
}