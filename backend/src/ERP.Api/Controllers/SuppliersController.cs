using System.Data.Common;
using ERP.Application.Party.Suppliers;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/suppliers")]
public sealed class SuppliersController : ControllerBase
{
    private readonly ISupplierRepository _repository;

    public SuppliersController(ISupplierRepository repository) => _repository = repository;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SupplierListItemDto>>> GetAll(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] bool includeInactive = false,
        [FromQuery] int limit = 100,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var filter = new SupplierFilter
            {
                Search = search,
                Status = status,
                IncludeInactive = includeInactive,
                Limit = limit,
                Offset = offset,
            };
            return Ok(await _repository.GetAllAsync(filter, cancellationToken));
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("{supplierId:long}")]
    public async Task<ActionResult<SupplierDetailDto>> GetById(
        long supplierId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var supplier = await _repository.GetByIdAsync(supplierId, cancellationToken);
            return supplier is null
                ? NotFound(new { message = "Supplier was not found." })
                : Ok(supplier);
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateSupplierRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var supplierId = await _repository.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { supplierId }, new { supplierId });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("{supplierId:long}")]
    public async Task<IActionResult> Update(
        long supplierId,
        [FromBody] UpdateSupplierRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _repository.UpdateAsync(supplierId, request, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("{supplierId:long}/credit-limit")]
    public async Task<IActionResult> SetCreditLimit(
        long supplierId,
        [FromBody] SetSupplierCreditLimitRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _repository.SetCreditLimitAsync(supplierId, request, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("{supplierId:long}/payment-terms")]
    public async Task<IActionResult> SetPaymentTerms(
        long supplierId,
        [FromBody] SetSupplierPaymentTermsRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _repository.SetPaymentTermsAsync(supplierId, request, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("{supplierId:long}/balance")]
    public async Task<ActionResult<object>> GetBalance(
        long supplierId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var balance = await _repository.GetBalanceAsync(supplierId, cancellationToken);
            return Ok(new { supplierId, balance });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("{supplierId:long}/transactions")]
    public async Task<ActionResult<IReadOnlyList<SupplierTransactionDto>>> GetTransactions(
        long supplierId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await _repository.GetTransactionsAsync(supplierId, cancellationToken));
        }
        catch (Exception ex) { return MapException(ex); }
    }

    private ActionResult MapException(Exception exception)
    {
        if (exception is ArgumentException) return BadRequest(new { message = exception.Message });
        if (exception is KeyNotFoundException) return NotFound(new { message = exception.Message });
        if (exception is InvalidOperationException) return Conflict(new { message = exception.Message });
        if (exception is DbException) return Conflict(new { message = "The database rejected the change. Check unique values (such as the supplier code) and referenced records." });
        return Problem(title: "Supplier operation failed", detail: exception.Message, statusCode: 500);
    }
}
