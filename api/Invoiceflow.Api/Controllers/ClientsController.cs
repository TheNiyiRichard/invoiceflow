using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

// Anyone on the account can read. Changes need the Owner or an Accountant.
[ApiController]
[Authorize]
[Route("api/clients")]
public class ClientsController(AppDbContext db, CurrentUser currentUser, AuditLog audit) : ControllerBase
{
    // The account being worked in: your own, or the one you joined. [Authorize] means it's never null here.
    string AccountId => currentUser.AccountId!;

    // Every query starts here: only this account's clients
    IQueryable<Client> MyClients => db.Clients.Where(c => c.OwnerId == AccountId);

    [HttpGet]
    public async Task<List<ClientDto>> GetAll() =>
        await MyClients.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new ClientDto(c.Id, c.Name, c.Email, c.Company, c.Address, c.CreatedAt))
            .ToListAsync();

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ClientDto>> GetOne(Guid id)
    {
        var client = await MyClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        return client is null ? NotFound() : ToDto(client);
    }

    [HttpPost]
    [Authorize(Policy = TeamPolicies.CanEdit)]
    public async Task<ActionResult<ClientDto>> Create(ClientInput input)
    {
        var client = new Client { Id = Guid.NewGuid(), OwnerId = AccountId };
        Apply(client, input);
        db.Clients.Add(client);
        await db.SaveChangesAsync();
        await audit.WriteAsync(AccountId, "client.created", client.Name, client.Id);
        return CreatedAtAction(nameof(GetOne), new { id = client.Id }, ToDto(client));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = TeamPolicies.CanEdit)]
    public async Task<ActionResult<ClientDto>> Update(Guid id, ClientInput input)
    {
        var client = await MyClients.FirstOrDefaultAsync(c => c.Id == id);
        if (client is null) return NotFound();
        Apply(client, input);
        await db.SaveChangesAsync();
        await audit.WriteAsync(AccountId, "client.updated", client.Name, client.Id);
        return ToDto(client);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = TeamPolicies.CanEdit)]
    public async Task<IActionResult> Delete(Guid id)
    {
        var client = await MyClients.FirstOrDefaultAsync(c => c.Id == id);
        if (client is null) return NotFound();

        // Invoices are financial records, so their client can't disappear
        if (await db.Invoices.AnyAsync(i => i.ClientId == id))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "This client has invoices, so it can't be deleted.");

        db.Clients.Remove(client);
        await db.SaveChangesAsync();
        await audit.WriteAsync(AccountId, "client.deleted", client.Name, client.Id);
        return NoContent();
    }

    static void Apply(Client c, ClientInput i)
    {
        c.Name = i.Name.Trim();
        c.Email = i.Email.Trim().ToLowerInvariant();
        c.Company = string.IsNullOrWhiteSpace(i.Company) ? null : i.Company.Trim();
        c.Address = string.IsNullOrWhiteSpace(i.Address) ? null : i.Address.Trim();
    }

    static ClientDto ToDto(Client c) => new(c.Id, c.Name, c.Email, c.Company, c.Address, c.CreatedAt);
}