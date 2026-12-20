using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Infrastructure.Persistence;

namespace ERP.Api.Controllers;

[ApiController, Route("api/v1/entities")]
public sealed class EntitiesController(ErpDbContext db) : ControllerBase
{
    [HttpGet("activity")]
    public async Task<IActionResult> Activity([FromQuery] int limit = 200, CancellationToken ct = default)
    {
        var c=db.Database.GetDbConnection(); await c.OpenAsync(ct); await using var cmd=c.CreateCommand();
        cmd.CommandText="""
        SELECT a.audit_id,a.user_id,COALESCE(u.username,'System') actor,a.action,a.entity_type,a.entity_id,a.reason,a.new_values,a.occurred_at
        FROM audit.audit_logs a LEFT JOIN identity.users u ON u.user_id=a.user_id
        ORDER BY a.occurred_at DESC LIMIT @limit
        """;
        Add(cmd,"limit",Math.Clamp(limit,1,500)); var rows=new List<Dictionary<string,object?>>(); await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct)){var row=new Dictionary<string,object?>();for(var i=0;i<r.FieldCount;i++)row[r.GetName(i)]=await r.IsDBNullAsync(i,ct)?null:r.GetValue(i);rows.Add(row);} return Ok(rows);
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search = null, [FromQuery] string? role = null, [FromQuery] bool includeInactive = true, CancellationToken ct = default)
    {
        var c = db.Database.GetDbConnection(); await c.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
        SELECT e.entity_id,e.entity_code,e.name,e.phone,e.email,e.address,e.tax_number,e.commercial_registration_number,e.entity_type,e.status,e.created_at,e.updated_at last_activity_at,
          COALESCE(string_agg(DISTINCT er.role_code, ' + ' ORDER BY er.role_code),'') roles,
          cp.customer_type, cp.credit_limit customer_credit, sp.credit_limit supplier_credit,
          cp.payment_terms_days customer_terms, sp.payment_terms_days supplier_terms,
          COALESCE((SELECT SUM(-p.amount) FROM finance.payments p WHERE p.entity_id=e.entity_id AND p.payment_type='CUSTOMER' AND p.status='POSTED'),0) customer_balance,
          COALESCE((SELECT SUM(-p.amount) FROM finance.payments p WHERE p.entity_id=e.entity_id AND p.payment_type='SUPPLIER' AND p.status='POSTED'),0) supplier_balance
        FROM party.business_entities e JOIN party.entity_roles er ON er.entity_id=e.entity_id
        LEFT JOIN party.customer_profiles cp ON cp.entity_id=e.entity_id AND cp.status='ACTIVE' LEFT JOIN party.supplier_profiles sp ON sp.entity_id=e.entity_id AND sp.status='ACTIVE'
        WHERE (@search IS NULL OR e.name ILIKE '%'||@search||'%' OR e.phone ILIKE '%'||@search||'%' OR e.entity_code ILIKE '%'||@search||'%')
          AND (@role IS NULL OR er.role_code=@role) AND (@includeInactive OR e.status='ACTIVE')
        GROUP BY e.entity_id,cp.customer_type,cp.credit_limit,sp.credit_limit,cp.payment_terms_days,sp.payment_terms_days ORDER BY e.created_at DESC LIMIT 500
        """;
        Add(cmd,"search",search); Add(cmd,"role",role); Add(cmd,"includeInactive",includeInactive);
        var rows = new List<Dictionary<string,object?>>(); await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct)){var row=new Dictionary<string,object?>(); for(var i=0;i<r.FieldCount;i++) row[r.GetName(i)]=await r.IsDBNullAsync(i,ct)?null:r.GetValue(i); rows.Add(row);}
        return Ok(rows);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateEntityRequest x, CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(x.Name)||string.IsNullOrWhiteSpace(x.Phone)||x.Roles is null||x.Roles.Count==0) return BadRequest(new {message="Name, phone and at least one role are required."});
        if(x.CreditLimit<=0||x.PaymentTermsDays<=0) return BadRequest(new {message="Credit limit and payment terms must be greater than zero."});
        if(x.Roles.Any(v=>v is not("CUSTOMER" or "SUPPLIER"))) return BadRequest(new {message="Invalid role."});
        var c=db.Database.GetDbConnection(); await c.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct); await using var cmd=c.CreateCommand(); cmd.Transaction=tx;
        cmd.CommandText="INSERT INTO party.business_entities(entity_code,entity_type,legal_name,display_name,name,phone,email,address,tax_number,commercial_registration_number,notes) VALUES('ENT-'||nextval(pg_get_serial_sequence('party.business_entities','entity_id')::regclass),@type,@name,@name,@name,@phone,@email,@address,@tax,@commercial,@notes) RETURNING entity_id,entity_code";
        Add(cmd,"type",x.EntityType);Add(cmd,"name",x.Name);Add(cmd,"phone",x.Phone);Add(cmd,"email",x.Email);Add(cmd,"address",x.Address);Add(cmd,"tax",x.TaxNumber);Add(cmd,"commercial",x.CommercialRegistrationNumber);Add(cmd,"notes",x.Notes);
        await using var reader=await cmd.ExecuteReaderAsync(ct); await reader.ReadAsync(ct); var id=reader.GetInt64(0); var code=reader.GetString(1); await reader.CloseAsync();
        foreach(var role in x.Roles){cmd.CommandText="INSERT INTO party.entity_roles(entity_id,role_code) VALUES(@id,@role);";cmd.Parameters.Clear();Add(cmd,"id",id);Add(cmd,"role",role);await cmd.ExecuteNonQueryAsync(ct); if(role=="CUSTOMER"){cmd.CommandText="INSERT INTO party.customer_profiles(entity_id,customer_type,credit_limit,payment_terms_days) VALUES(@id,@ctype,@limit,@days)";cmd.Parameters.Clear();Add(cmd,"id",id);Add(cmd,"ctype",x.CustomerType??"RETAIL");Add(cmd,"limit",x.CreditLimit);Add(cmd,"days",x.PaymentTermsDays);await cmd.ExecuteNonQueryAsync(ct);} else {cmd.CommandText="INSERT INTO party.supplier_profiles(entity_id,credit_limit,payment_terms_days) VALUES(@id,@limit,@days)";cmd.Parameters.Clear();Add(cmd,"id",id);Add(cmd,"limit",x.CreditLimit);Add(cmd,"days",x.PaymentTermsDays);await cmd.ExecuteNonQueryAsync(ct);}}
        await tx.CommitAsync(ct); return Created($"/api/v1/entities/{id}",new {entityId=id,entityCode=code,roles=x.Roles});
    }

    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] CreateEntityRequest x, CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(x.Name)||string.IsNullOrWhiteSpace(x.Phone)||x.Roles is null||x.Roles.Count==0||x.Roles.Any(v=>v is not("CUSTOMER" or "SUPPLIER"))) return BadRequest(new {message="Name, phone and valid account roles are required."});
        if(x.CreditLimit<=0||x.PaymentTermsDays<=0) return BadRequest(new {message="Credit limit and payment terms must be greater than zero."});
        var c=db.Database.GetDbConnection(); await c.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await using var cmd=c.CreateCommand(); cmd.Transaction=tx;
        cmd.CommandText="UPDATE party.business_entities SET entity_type=@type,legal_name=@name,display_name=@name,name=@name,phone=@phone,email=@email,address=@address,tax_number=@tax,commercial_registration_number=@commercial,updated_at=now(),version=version+1 WHERE entity_id=@id";
        Add(cmd,"id",id);Add(cmd,"type",x.EntityType);Add(cmd,"name",x.Name);Add(cmd,"phone",x.Phone);Add(cmd,"email",x.Email);Add(cmd,"address",x.Address);Add(cmd,"tax",x.TaxNumber);Add(cmd,"commercial",x.CommercialRegistrationNumber);
        if(await cmd.ExecuteNonQueryAsync(ct)==0) return NotFound(new {message="Account not found."});
        cmd.Parameters.Clear(); cmd.CommandText="UPDATE party.customer_profiles SET status='INACTIVE',updated_at=now() WHERE entity_id=@id; UPDATE party.supplier_profiles SET status='INACTIVE',updated_at=now() WHERE entity_id=@id; DELETE FROM party.entity_roles WHERE entity_id=@id;"; Add(cmd,"id",id); await cmd.ExecuteNonQueryAsync(ct);
        foreach(var role in x.Roles.Distinct())
        {
            cmd.Parameters.Clear();cmd.CommandText="INSERT INTO party.entity_roles(entity_id,role_code) VALUES(@id,@role)";Add(cmd,"id",id);Add(cmd,"role",role);await cmd.ExecuteNonQueryAsync(ct);
            cmd.Parameters.Clear();cmd.CommandText=role=="CUSTOMER"
                ? "INSERT INTO party.customer_profiles(entity_id,customer_type,credit_limit,payment_terms_days) VALUES(@id,@ctype,@limit,@days) ON CONFLICT(entity_id) DO UPDATE SET customer_type=EXCLUDED.customer_type,credit_limit=EXCLUDED.credit_limit,payment_terms_days=EXCLUDED.payment_terms_days,status='ACTIVE',updated_at=now()"
                : "INSERT INTO party.supplier_profiles(entity_id,credit_limit,payment_terms_days) VALUES(@id,@limit,@days) ON CONFLICT(entity_id) DO UPDATE SET credit_limit=EXCLUDED.credit_limit,payment_terms_days=EXCLUDED.payment_terms_days,status='ACTIVE',updated_at=now()";
            Add(cmd,"id",id);Add(cmd,"limit",x.CreditLimit);Add(cmd,"days",x.PaymentTermsDays);if(role=="CUSTOMER")Add(cmd,"ctype",x.CustomerType??"RETAIL");await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return Ok(new {entityId=id});
    }
    [HttpPatch("{id:long}/status")]
    public async Task<IActionResult> SetStatus(long id, [FromBody] EntityStatusRequest request, CancellationToken ct)
    {
        if(request.Status is not ("ACTIVE" or "INACTIVE")) return BadRequest(new {message="Invalid status."});
        var c=db.Database.GetDbConnection(); await c.OpenAsync(ct); await using var cmd=c.CreateCommand();
        cmd.CommandText="UPDATE party.business_entities SET status=@status,updated_at=now(),version=version+1 WHERE entity_id=@id";
        Add(cmd,"status",request.Status); Add(cmd,"id",id);
        return await cmd.ExecuteNonQueryAsync(ct)==0 ? NotFound() : Ok(new {entityId=id,status=request.Status});
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c=db.Database.GetDbConnection(); await c.OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await using var cmd=c.CreateCommand(); cmd.Transaction=tx;
        cmd.CommandText="SELECT entity_id FROM party.business_entities WHERE entity_id=@id FOR UPDATE"; Add(cmd,"id",id);
        if(await cmd.ExecuteScalarAsync(ct) is null) return NotFound();
        // Preserve accounts referenced by business documents, including legacy tables without foreign keys.
        cmd.Parameters.Clear(); cmd.CommandText="""
            SELECT table_schema,table_name,column_name FROM information_schema.columns
            WHERE table_schema IN ('party','inventory','procurement','sales','returns','finance','catalog')
              AND column_name IN ('entity_id','customer_id','supplier_id','payee_entity_id')
              AND NOT (table_schema='party' AND table_name IN ('business_entities','entity_roles','customer_profiles','supplier_profiles'))
            """;
        var refs=new List<(string Schema,string Table,string Column)>();
        await using(var reader=await cmd.ExecuteReaderAsync(ct))
            while(await reader.ReadAsync(ct)) refs.Add((reader.GetString(0),reader.GetString(1),reader.GetString(2)));
        static string Quote(string name) => "\""+name.Replace("\"","\"\"")+"\"";
        foreach(var item in refs)
        {
            cmd.Parameters.Clear(); Add(cmd,"id",id);
            cmd.CommandText=$"SELECT EXISTS(SELECT 1 FROM {Quote(item.Schema)}.{Quote(item.Table)} WHERE {Quote(item.Column)}=@id)";
            if(await cmd.ExecuteScalarAsync(ct) is true) return Conflict(new {message="This account has related records. Deactivate it instead."});
        }
        cmd.Parameters.Clear(); Add(cmd,"id",id);
        cmd.CommandText="DELETE FROM party.entity_roles WHERE entity_id=@id; DELETE FROM party.customer_profiles WHERE entity_id=@id; DELETE FROM party.supplier_profiles WHERE entity_id=@id; DELETE FROM party.business_entities WHERE entity_id=@id;";
        await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct); return NoContent();
    }

    static void Add(System.Data.Common.DbCommand c,string n,object? v){var p=c.CreateParameter();p.ParameterName=n;if(v is null)p.DbType=System.Data.DbType.String;p.Value=v??DBNull.Value;c.Parameters.Add(p);}
}
public sealed record EntityStatusRequest(string Status);
public sealed record CreateEntityRequest(string Name,string Phone,List<string> Roles,string EntityType="PERSON",string? Email=null,string? Address=null,string? TaxNumber=null,string? CommercialRegistrationNumber=null,string? Notes=null,string? CustomerType=null,decimal CreditLimit=0,int PaymentTermsDays=0,decimal OpeningBalance=0,string? FinancialNotes=null);
