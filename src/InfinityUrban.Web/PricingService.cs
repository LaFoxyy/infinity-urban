using System.Text.Json;
using Stayline;

namespace InfinityUrban.Web;

public sealed record PricingRules(decimal Base,decimal Min,decimal? Max,int? MinStay);
public sealed record PricingLink(Guid RoomId,Guid PropertyId,Guid RatePlanId,string ListingId,string Pms,string Currency,PricingRules? DraftRules);
public sealed record PricingOnboarding(Guid RoomId,Guid RequestedBy,DateTimeOffset RequestedAt);
public sealed record PricingSnapshot(Guid Id,Guid Actor,DateTimeOffset At,string Action,PricingLink[] Links,PricingOnboarding[] Onboarding,decimal AirbnbMarkup,decimal BookingMarkup);
public sealed class PricingState
{
    public string Revision{get;set;}="initial";
    public PricingLink[] Links{get;set;}=[];
    public PricingOnboarding[] Onboarding{get;set;}=[];
    public decimal AirbnbMarkup{get;set;}=10;
    public decimal BookingMarkup{get;set;}=20;
    public PricingSnapshot[] History{get;set;}=[];
}
public sealed record PricingLinkInput(string Revision,Guid RoomId,Guid RatePlanId,string ListingId,string Pms,bool Confirm);
public sealed record PricingRulesInput(string Revision,PricingRules Rules);
public sealed record PricingMarkupInput(string Revision,decimal Airbnb,decimal Booking);
public sealed record PricingRevisionInput(string Revision);
public sealed record PricingRestoreInput(string Revision,Guid SnapshotId);
public sealed record PricingPreviewInput(Guid RoomId,DateOnly From,DateOnly To);

// Independent private catalog. No changes to the approved operational DB, workers or API.
// All mutations here are local drafts. This service intentionally has no external writer.
public sealed class PricingService(CatalogFiles files,ChannexClient channex,PriceLabsClient priceLabs,RemoteAccommodationService catalog)
{
    private static readonly Guid StoreLock=new("bb56bf64-5e85-4c6c-a963-9c41f7d00d59");
    private const string Store="pricing-workspace-v1";
    public async Task<PricingState> State()=>await files.Load<PricingState>(Store)??new();
    public async Task<object> Workspace(CancellationToken ct)
    {
        var state=await State();var inventory=await catalog.ExpenseCatalog(ct);
        return new{mode="preview",externalWritesEnabled=false,configured=priceLabs.Configured,partnerOnboardingAvailable=false,state,catalog=inventory,fetchedAt=DateTimeOffset.UtcNow};
    }
    private async Task<PricingState> Current(string revision)
    {
        var state=await State();
        if(state.Revision!=revision)throw new PortalError(409,"A precificação foi alterada. Atualize antes de salvar.");
        return state;
    }
    private async Task<PricingState> Save(PricingState state,Guid actor,string action,Action change)
    {
        var before=new PricingSnapshot(Guid.NewGuid(),actor,DateTimeOffset.UtcNow,action,state.Links,state.Onboarding,state.AirbnbMarkup,state.BookingMarkup);
        change();state.History=state.History.Append(before).TakeLast(100).ToArray();state.Revision=Guid.NewGuid().ToString("N");
        await files.Save(Store,state);return state;
    }
    private async Task<(Guid Property,string Currency)> Room(Guid id,CancellationToken ct)
    {
        if(id==Guid.Empty)throw new PortalError(400,"Selecione um apartamento.");
        var room=(await channex.ReadStagingJsonAsync($"room_types/{id:D}",ct)).GetProperty("data");
        if(RemoteAccommodationService.Text(room,"id")!=id.ToString()||!Guid.TryParse(RemoteAccommodationService.Parent(room,"property"),out var property))throw new PortalError(409,"O apartamento não corresponde ao cadastro da Channex.");
        var building=(await channex.ReadStagingJsonAsync($"properties/{property:D}",ct)).GetProperty("data");
        var currency=RemoteAccommodationService.Text(RemoteAccommodationService.Attributes(building),"currency");
        if(currency is null||currency.Length!=3)throw new PortalError(409,"Confira a moeda do prédio na Channex.");
        return(property,currency);
    }
    private async Task ValidateRate(Guid id,Guid room,Guid property,CancellationToken ct)
    {
        if(id==Guid.Empty)throw new PortalError(400,"Selecione o plano tarifário.");
        var rate=(await channex.ReadStagingJsonAsync($"rate_plans/{id:D}",ct)).GetProperty("data");var a=RemoteAccommodationService.Attributes(rate);
        if(RemoteAccommodationService.Text(rate,"id")!=id.ToString()||RemoteAccommodationService.Parent(rate,"room_type")!=room.ToString()||RemoteAccommodationService.Parent(rate,"property")!=property.ToString()
            ||RemoteAccommodationService.Text(a,"sell_mode")!="per_room"||RemoteAccommodationService.Text(a,"rate_mode")!="manual")
            throw new PortalError(409,"Selecione uma tarifa manual por apartamento, pertencente ao prédio e ao apartamento escolhidos.");
    }
    public async Task<object> Rates(Guid room,CancellationToken ct)
    {
        var parent=await Room(room,ct);
        return (await channex.FetchCollectionAsync($"rate_plans?filter[property_id]={parent.Property:D}",ct))
            .Where(r=>RemoteAccommodationService.Parent(r,"room_type")==room.ToString()&&RemoteAccommodationService.Parent(r,"property")==parent.Property.ToString())
            .Select(r=>new{id=RemoteAccommodationService.Text(r,"id"),title=RemoteAccommodationService.Text(RemoteAccommodationService.Attributes(r),"title"),supported=RemoteAccommodationService.Text(RemoteAccommodationService.Attributes(r),"sell_mode")=="per_room"&&RemoteAccommodationService.Text(RemoteAccommodationService.Attributes(r),"rate_mode")=="manual"}).ToArray();
    }
    public async Task<PricingState> Link(PricingLinkInput input,Guid actor,CancellationToken ct)
    {
        if(!input.Confirm||string.IsNullOrWhiteSpace(input.ListingId)||input.ListingId.Length>200||string.IsNullOrWhiteSpace(input.Pms)||input.Pms.Length>100)throw new PortalError(400,"Selecione o anúncio e confirme o vínculo para validação.");
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);var room=await Room(input.RoomId,ct);
        await ValidateRate(input.RatePlanId,input.RoomId,room.Property,ct);
        var listing=(await priceLabs.Listings(ct)).SingleOrDefault(l=>l.Id==input.ListingId&&l.Pms==input.Pms)??throw new PortalError(400,"O anúncio não pertence à conta PriceLabs conectada.");
        if(listing.Currency!=room.Currency)throw new PortalError(409,"A moeda do anúncio difere da moeda do prédio. Não fazemos conversão automática.");
        if(state.Links.Any(l=>l.RoomId!=input.RoomId&&((l.ListingId==input.ListingId&&l.Pms==input.Pms)||l.RatePlanId==input.RatePlanId)))throw new PortalError(409,"Este anúncio ou tarifa já foi associado a outro apartamento.");
        var link=new PricingLink(input.RoomId,room.Property,input.RatePlanId,listing.Id,listing.Pms,listing.Currency,null);
        var existing=state.Links.SingleOrDefault(l=>l.RoomId==input.RoomId);
        if(existing is not null&&existing.ListingId==link.ListingId&&existing.Pms==link.Pms&&existing.RatePlanId==link.RatePlanId)return state;
        return await Save(state,actor,"link",()=>{state.Links=state.Links.Where(l=>l.RoomId!=input.RoomId).Append(link).ToArray();state.Onboarding=state.Onboarding.Where(o=>o.RoomId!=input.RoomId).ToArray();});
    }
    public async Task<PricingState> Rules(Guid room,PricingRulesInput input,Guid actor)
    {
        var rule=input.Rules;
        if(rule is null||rule.Min<=0||rule.Base<rule.Min||rule.Base>10000000||rule.Max is {} max&&(max<rule.Base||max>10000000)||rule.MinStay is <1 or >730)
            throw new PortalError(400,"Confira mínimo, base, máximo e estadia mínima. O preço base deve ficar entre os limites.");
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);
        if(!state.Links.Any(l=>l.RoomId==room))throw new PortalError(409,"Prepare o vínculo do apartamento antes de configurar as regras.");
        return await Save(state,actor,"rules",()=>state.Links=state.Links.Select(l=>l.RoomId==room?l with{DraftRules=rule}:l).ToArray());
    }
    public async Task<PricingState> Markups(PricingMarkupInput input,Guid actor)
    {
        if(input.Airbnb is <0 or >100||input.Booking is <0 or >100)throw new PortalError(400,"As margens devem ficar entre 0% e 100%.");
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);
        return await Save(state,actor,"markups",()=>{state.AirbnbMarkup=input.Airbnb;state.BookingMarkup=input.Booking;});
    }
    public async Task<PricingState> Remove(Guid room,PricingRevisionInput input,Guid actor)
    {
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);
        return await Save(state,actor,"unlink",()=>{state.Links=state.Links.Where(l=>l.RoomId!=room).ToArray();state.Onboarding=state.Onboarding.Where(o=>o.RoomId!=room).ToArray();});
    }
    public async Task<PricingState> RequestCreation(Guid room,PricingRevisionInput input,Guid actor,CancellationToken ct)
    {
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);await Room(room,ct);
        if(state.Links.Any(l=>l.RoomId==room))throw new PortalError(409,"Este apartamento já tem um anúncio vinculado. Confira antes de solicitar outro.");
        if(state.Onboarding.Any(o=>o.RoomId==room))return state;
        return await Save(state,actor,"onboarding-request",()=>state.Onboarding=state.Onboarding.Append(new(room,actor,DateTimeOffset.UtcNow)).ToArray());
    }
    public async Task<PricingState> Restore(PricingRestoreInput input,Guid actor)
    {
        using var gate=files.Lock(StoreLock);var state=await Current(input.Revision);
        var snapshot=state.History.SingleOrDefault(h=>h.Id==input.SnapshotId)??throw new PortalError(404,"O ponto de retorno local não está disponível.");
        return await Save(state,actor,"restore",()=>{state.Links=snapshot.Links;state.Onboarding=snapshot.Onboarding;state.AirbnbMarkup=snapshot.AirbnbMarkup;state.BookingMarkup=snapshot.BookingMarkup;});
    }
    public static decimal Markup(decimal rate,decimal percent)=>decimal.Round(rate*(1+percent/100),2,MidpointRounding.AwayFromZero);
    public async Task<object> Preview(PricingPreviewInput input,CancellationToken ct)
    {
        if(input.From==default||input.To<input.From||input.To.DayNumber-input.From.DayNumber>89)throw new PortalError(400,"Selecione um período de até 90 dias.");
        var state=await State();var link=state.Links.SingleOrDefault(l=>l.RoomId==input.RoomId)??throw new PortalError(409,"Vincule o apartamento antes de consultar a prévia.");
        var room=await Room(link.RoomId,ct);await ValidateRate(link.RatePlanId,link.RoomId,room.Property,ct);
        var listing=(await priceLabs.Listings(ct)).SingleOrDefault(l=>l.Id==link.ListingId&&l.Pms==link.Pms)??throw new PortalError(409,"O anúncio não está mais disponível na conta PriceLabs.");
        var prices=await priceLabs.Prices(link.ListingId,link.Pms,input.From,input.To,ct);
        if(room.Property!=link.PropertyId||room.Currency!=link.Currency||listing.Currency!=link.Currency||prices.Currency!=link.Currency)throw new PortalError(409,"O vínculo ou a moeda foi alterado. Confira o apartamento antes de continuar.");
        var warnings=new List<string>{"Prévia de validação: nenhuma tarifa, regra ou margem foi enviada aos canais.","Confira se os preços de origem já incluem margens para evitar aplicação duplicada.","A disponibilidade e os bloqueios continuam no calendário do PMS; não são derivados dos preços do PriceLabs."};
        if(link.DraftRules is not null)warnings.Add("As regras em rascunho não foram aplicadas no PriceLabs e não alteram esta prévia.");
        if(prices.HasLosPricing)warnings.Add("Há regras por duração de estadia. Esta prévia diária não representa o total final de uma reserva.");
        if(prices.RefreshedAt is null||prices.RefreshedAt<DateTimeOffset.UtcNow.AddHours(-48))warnings.Add("A atualização de origem está antiga ou sem data confirmada.");
        if(link.Pms!="channex")warnings.Add("O anúncio ainda usa outro provedor de origem. A migração da conexão está pendente.");
        return new{mode="preview",externalWritesEnabled=false,revision=state.Revision,link,currency=prices.Currency,refreshedAt=prices.RefreshedAt,warnings,
            days=prices.Days.Select(d=>new{d.Date,source=d.Price,airbnb=Markup(d.Price,state.AirbnbMarkup),booking=Markup(d.Price,state.BookingMarkup),d.MinStay,d.CheckIn,d.CheckOut,d.WeeklyDiscount,d.MonthlyDiscount,d.ExtraPersonFee,d.ExtraPersonTrigger}),
            rules=listing,markups=new{airbnb=state.AirbnbMarkup,booking=state.BookingMarkup,basis="accommodation_only"}};
    }
}
