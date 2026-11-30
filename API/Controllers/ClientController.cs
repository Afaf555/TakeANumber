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
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace API.Controllers;

[AllowAnonymous]
public class ClientController(ITicketRepository ticketRepository,
    ICounterRepository counterRepository,
    IHubContext<QueueHub> hubContext, ActivityLogger logger) : BaseApiController
{
    [HttpGet("services")]
    public async Task<ActionResult<IReadOnlyList<ServiceDto>>> GetServices()
    {
        return Ok(await ticketRepository.GetServicesAsync());
    }

    [HttpPost("tickets")]
    public async Task<ActionResult<TicketDto>> CreateTicket(CreateTicketsDto dto)
    {
        if (User.IsInRole("Admin") || User.IsInRole("Employee")) return Forbid();
        if (!await ticketRepository.ServiceExistsAsync(dto.ServiceId))
        {
            return BadRequest("Service does not exist");
        }

        var result = await ticketRepository.RetryOnFailureAsync<(ActionResult? Error, int TicketId)>(async () =>
        {
            await using var transaction = await ticketRepository.BeginTransactionAsync();

            var ticket = new Ticket
            {
                Status = TicketStatus.InQueue,
                ServiceId = dto.ServiceId,
                Number = await ticketRepository.TakeNextNumberAsync(),
                CreatedAt = DateTime.UtcNow,
                TicketDate = LocalTime.Today()
            };
            ticketRepository.AddTicket(ticket);

            try
            {
                if (!await ticketRepository.SaveAllAsync())
                    return (BadRequest("Problem creating ticket"), 0);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                
                return (Conflict("Ticket number already taken, please try again"), 0);
            }

            await transaction.CommitAsync();
            return (null, ticket.Id);
        });

        if (result.Error != null) return result.Error;

        var created = await ticketRepository.GetTicketAsync(result.TicketId);
        if (created == null) return BadRequest("Problem creating ticket");

        await logger.LogAsync(LogActions.TicketCreated, "Ticket", result.TicketId, created.Code);

        await hubContext.Clients.All.SendAsync("QueuesUpdated",
            await counterRepository.GetServiceQueuesAsync());

        return created;
    }

    [HttpGet("tickets/{id}")]
    public async Task<ActionResult<TicketDto>> GetTicket(int id)
    {
        var ticket = await ticketRepository.GetTicketAsync(id);
        return ticket == null ? NotFound() : ticket;
    }
}