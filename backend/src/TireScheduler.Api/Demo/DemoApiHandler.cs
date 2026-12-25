using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.Auth;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.MasterData.Products;
using TireScheduler.Api.Modules.MasterData.Routings;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Queries.Machines;
using TireScheduler.Api.Queries.Orders;
using TireScheduler.Api.Queries.Schedule;
using TireScheduler.Api.Security;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

internal sealed partial class DemoApiHandler
{
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly TimeProvider _timeProvider;

    public DemoApiHandler(
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> jsonOptions,
        TimeProvider timeProvider)
    {
        _jsonOptions = jsonOptions.Value.SerializerOptions;
        _timeProvider = timeProvider;
    }

    public async Task<bool> TryHandleAsync(HttpContext context, DemoSandbox sandbox)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/api/v1/", StringComparison.Ordinal))
        {
            return false;
        }

        string method = context.Request.Method;
        string rel = path["/api/v1".Length..];

        if (rel is "/auth/antiforgery-token" or "/auth/sign-in" || rel.StartsWith("/demo/", StringComparison.Ordinal))
        {
            return false;
        }

        if (rel == "/me" && HttpMethods.IsGet(method))
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, new CurrentUserResponse
            {
                Name = "Demo Planner",
                Email = "demo@local",
                Role = UserRole.Planner,
                CanPlan = true,
                CanAdminister = false,
            });
            return true;
        }

        if (IsMasterDataWrite(method, rel))
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status403Forbidden,
                ProblemCodes.AuthForbidden,
                "Master data is read-only in Demo Mode.");
        }

        DateTimeOffset realNow = _timeProvider.GetUtcNow();
        DemoState state = sandbox.State;
        DateTimeOffset now;
        lock (state.SyncRoot)
        {
            now = state.AdvanceClock(realNow);
        }

        if (HttpMethods.IsGet(method))
        {
            if (rel == "/resource-types")
            {
                List<ResourceTypeResponse> payload;
                lock (state.SyncRoot)
                {
                    payload = state.ResourceTypes.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(t => new ResourceTypeResponse { Id = t.Id, Name = t.Name, Kind = t.Kind }).ToList();
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (rel == "/resources")
            {
                List<ResourceViewResponse> payload;
                lock (state.SyncRoot)
                {
                    payload = ListResources(state, now);
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (MatchInt(ResourceRoute(), rel, out int resourceId))
            {
                ResourceViewResponse payload;
                lock (state.SyncRoot)
                {
                    payload = GetResource(state, resourceId, now);
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (rel == "/calendars")
            {
                CalendarResponse cal;
                lock (state.SyncRoot)
                {
                    cal = new CalendarResponse
                    {
                        Id = state.Calendar.Id,
                        Name = state.Calendar.Name,
                        IsPlantDefault = state.Calendar.IsPlantDefault,
                        TimeZone = state.Calendar.TimeZone,
                        Shifts = state.Calendar.Shifts.Select(s => new CalendarShiftResponse
                        {
                            Weekday = s.Weekday,
                            Start = DemoState.FormatMinute(s.StartMinute),
                            End = DemoState.FormatMinute(s.EndMinute),
                        }).ToList(),
                    };
                }

                await WriteJsonAsync(context, 200, new[] { cal });
                return true;
            }

            if (rel == "/holidays")
            {
                List<HolidayResponse> payload;
                lock (state.SyncRoot)
                {
                    payload = state.Holidays.OrderBy(h => h.Date)
                        .Select(h => new HolidayResponse { Id = h.Id, Date = h.Date, Name = h.Name }).ToList();
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (rel == "/products")
            {
                List<ProductResponse> payload;
                lock (state.SyncRoot)
                {
                    payload = state.Products.OrderBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
                        .Select(p => new ProductResponse { Id = p.Id, Code = p.Code, Name = p.Name, Spec = p.Spec }).ToList();
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (MatchInt(ProductRoutingRoute(), rel, out int routingProductId))
            {
                RoutingResponse payload;
                lock (state.SyncRoot)
                {
                    payload = GetRouting(state, routingProductId);
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }
        }

        if (MatchInt(UnavailabilitiesRoute(), rel, out int unavailResId))
        {
            if (HttpMethods.IsGet(method))
            {
                List<UnavailabilityResponse> payload;
                lock (state.SyncRoot)
                {
                    EnsureResourceExists(state, unavailResId);
                    payload = state.Unavailabilities
                        .Where(u => u.ResourceId == unavailResId)
                        .OrderBy(u => u.Start)
                        .Select(ToUnavailabilityResponse).ToList();
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (HttpMethods.IsPost(method))
            {
                UnavailabilityRequest body = await ReadJsonAsync<UnavailabilityRequest>(context);
                UnavailabilityResponse created;
                lock (state.SyncRoot)
                {
                    created = CreateUnavailability(state, unavailResId, body);
                }

                await WriteJsonAsync(context, StatusCodes.Status201Created, created);
                return true;
            }
        }

        if (MatchTwoInts(UnavailabilityItemRoute(), rel, out int itemResId, out int unavailId))
        {
            if (HttpMethods.IsPut(method))
            {
                UnavailabilityRequest body = await ReadJsonAsync<UnavailabilityRequest>(context);
                UnavailabilityResponse updated;
                lock (state.SyncRoot)
                {
                    updated = UpdateUnavailability(state, itemResId, unavailId, body);
                }

                await WriteJsonAsync(context, 200, updated);
                return true;
            }

            if (HttpMethods.IsDelete(method))
            {
                lock (state.SyncRoot)
                {
                    DeleteUnavailability(state, itemResId, unavailId);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }
        }

        if (rel == "/orders")
        {
            if (HttpMethods.IsGet(method))
            {
                OrderPageResponse page;
                lock (state.SyncRoot)
                {
                    page = ListOrders(state, context.Request.Query, now);
                }

                await WriteJsonAsync(context, 200, page);
                return true;
            }

            if (HttpMethods.IsPost(method))
            {
                OrderRequest body = await ReadJsonAsync<OrderRequest>(context);
                OrderCreatedResponse created;
                lock (state.SyncRoot)
                {
                    created = CreateOrder(state, body, now);
                }

                await WriteJsonAsync(context, StatusCodes.Status201Created, created);
                return true;
            }
        }

        if (MatchInt(OrderItemRoute(), rel, out int orderId))
        {
            if (HttpMethods.IsGet(method))
            {
                OrderResponse detail;
                lock (state.SyncRoot)
                {
                    detail = GetOrder(state, orderId, now);
                }

                await WriteJsonAsync(context, 200, detail);
                return true;
            }

            if (HttpMethods.IsPut(method))
            {
                OrderRequest body = await ReadJsonAsync<OrderRequest>(context);
                lock (state.SyncRoot)
                {
                    UpdateOrder(state, orderId, body);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }

            if (HttpMethods.IsDelete(method))
            {
                lock (state.SyncRoot)
                {
                    DeleteOrder(state, orderId, now);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }
        }

        if (MatchInt(OrderCancelRoute(), rel, out int cancelOrderId) && HttpMethods.IsPost(method))
        {
            lock (state.SyncRoot)
            {
                CancelOrder(state, cancelOrderId, now);
            }

            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return true;
        }

        if (MatchInt(LotProgressRoute(), rel, out int progressLotId))
        {
            if (HttpMethods.IsPut(method))
            {
                LotProgressRequest body = await ReadJsonAsync<LotProgressRequest>(context);
                LotProgressResponse updated;
                lock (state.SyncRoot)
                {
                    updated = RecordProgress(state, progressLotId, body, now);
                }

                await WriteJsonAsync(context, 200, updated);
                return true;
            }

            if (HttpMethods.IsDelete(method))
            {
                lock (state.SyncRoot)
                {
                    ClearProgress(state, progressLotId);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }
        }

        if (rel == "/versions")
        {
            if (HttpMethods.IsGet(method))
            {
                IReadOnlyList<ScheduleVersionResponse> payload;
                lock (state.SyncRoot)
                {
                    payload = DemoSchedulingHandler.ListVersions(state);
                }

                await WriteJsonAsync(context, 200, payload);
                return true;
            }

            if (HttpMethods.IsPost(method))
            {
                CreateScheduleVersionRequest body = await ReadJsonAsync<CreateScheduleVersionRequest>(context);
                ScheduleVersionResponse created;
                lock (state.SyncRoot)
                {
                    created = DemoSchedulingHandler.CreateVersion(state, body);
                }

                await WriteJsonAsync(context, StatusCodes.Status201Created, created);
                return true;
            }
        }

        if (MatchInt(VersionItemRoute(), rel, out int versionId))
        {
            if (HttpMethods.IsPut(method))
            {
                RenameScheduleVersionRequest body = await ReadJsonAsync<RenameScheduleVersionRequest>(context);
                ScheduleVersionResponse updated;
                lock (state.SyncRoot)
                {
                    updated = DemoSchedulingHandler.RenameVersion(state, versionId, body);
                }

                await WriteJsonAsync(context, 200, updated);
                return true;
            }

            if (HttpMethods.IsDelete(method))
            {
                lock (state.SyncRoot)
                {
                    DemoSchedulingHandler.DeleteVersion(state, versionId);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }
        }

        if (MatchInt(VersionDiffRoute(), rel, out int diffVersionId) && HttpMethods.IsGet(method))
        {
            ScenarioDiffResponse payload;
            lock (state.SyncRoot)
            {
                payload = DemoSchedulingHandler.GetDiff(state, diffVersionId, now);
            }

            await WriteJsonAsync(context, 200, payload);
            return true;
        }

        if (MatchInt(VersionPublishRoute(), rel, out int publishVersionId) && HttpMethods.IsPost(method))
        {
            PublishScheduleVersionRequest body = await ReadJsonAsync<PublishScheduleVersionRequest>(context);
            PublishScheduleVersionResponse result;
            lock (state.SyncRoot)
            {
                result = DemoSchedulingHandler.Publish(state, publishVersionId, body, now);
            }

            await WriteJsonAsync(context, 200, result);
            return true;
        }

        Match pm = PlacementRoute().Match(rel);
        if (pm.Success)
        {
            string rawVer = pm.Groups[1].Value;
            int lotId = int.Parse(pm.Groups[2].Value, CultureInfo.InvariantCulture);
            if (HttpMethods.IsPut(method))
            {
                LotPlacementRequest body = await ReadJsonAsync<LotPlacementRequest>(context);
                LotPlacementResponse result;
                lock (state.SyncRoot)
                {
                    result = DemoSchedulingHandler.PlaceLot(state, rawVer, lotId, body);
                }

                await WriteJsonAsync(context, 200, result);
                return true;
            }

            if (HttpMethods.IsDelete(method))
            {
                lock (state.SyncRoot)
                {
                    DemoSchedulingHandler.RemovePlacement(state, rawVer, lotId);
                }

                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return true;
            }
        }

        Match ppm = PlacementPreviewRoute().Match(rel);
        if (ppm.Success && HttpMethods.IsPost(method))
        {
            string rawVer = ppm.Groups[1].Value;
            int lotId = int.Parse(ppm.Groups[2].Value, CultureInfo.InvariantCulture);
            LotPlacementRequest body = await ReadJsonAsync<LotPlacementRequest>(context);
            PlacementPreviewResponse result;
            lock (state.SyncRoot)
            {
                result = DemoSchedulingHandler.PreviewPlacement(state, rawVer, lotId, body);
            }

            await WriteJsonAsync(context, 200, result);
            return true;
        }

        Match esm = EarliestSlotRoute().Match(rel);
        if (esm.Success && HttpMethods.IsGet(method))
        {
            string rawVer = esm.Groups[1].Value;
            int lotId = int.Parse(esm.Groups[2].Value, CultureInfo.InvariantCulture);
            int? resId = int.TryParse(context.Request.Query["resourceId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedRes) ? parsedRes : null;
            DateTimeOffset? notBefore = DateTimeOffset.TryParse(context.Request.Query["notBefore"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsedNb) ? parsedNb : null;
            EarliestSlotResponse result;
            lock (state.SyncRoot)
            {
                result = DemoSchedulingHandler.FindEarliestSlot(state, rawVer, lotId, resId, notBefore, now);
            }

            await WriteJsonAsync(context, 200, result);
            return true;
        }

        Match asapm = AsapProposalRoute().Match(rel);
        if (asapm.Success && HttpMethods.IsPost(method))
        {
            string rawVer = asapm.Groups[1].Value;
            int asapOrderId = int.Parse(asapm.Groups[2].Value, CultureInfo.InvariantCulture);
            DateTimeOffset? notBefore = DateTimeOffset.TryParse(context.Request.Query["notBefore"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsedNb) ? parsedNb : null;
            OrderProposalResponse result;
            lock (state.SyncRoot)
            {
                result = DemoSchedulingHandler.ProposeAsap(state, rawVer, asapOrderId, notBefore, now);
            }

            await WriteJsonAsync(context, 200, result);
            return true;
        }

        Match asapcm = AsapCommitRoute().Match(rel);
        if (asapcm.Success && HttpMethods.IsPost(method))
        {
            string rawVer = asapcm.Groups[1].Value;
            int asapOrderId = int.Parse(asapcm.Groups[2].Value, CultureInfo.InvariantCulture);
            OrderProposalCommitRequest body = await ReadJsonAsync<OrderProposalCommitRequest>(context);
            IReadOnlyList<LotPlacementResponse> result;
            lock (state.SyncRoot)
            {
                result = DemoSchedulingHandler.CommitAsap(state, rawVer, asapOrderId, body);
            }

            await WriteJsonAsync(context, 200, result);
            return true;
        }

        Match um = UnscheduledLotsRoute().Match(rel);
        if (um.Success && HttpMethods.IsGet(method))
        {
            IReadOnlyList<UnscheduledLotResponse> payload;
            lock (state.SyncRoot)
            {
                payload = DemoSchedulingHandler.ListUnscheduledLots(state, um.Groups[1].Value);
            }

            await WriteJsonAsync(context, 200, payload);
            return true;
        }

        Match cm = ConflictsRoute().Match(rel);
        if (cm.Success && HttpMethods.IsGet(method))
        {
            IReadOnlyList<ConflictedPlacementResponse> payload;
            lock (state.SyncRoot)
            {
                payload = DemoSchedulingHandler.ListConflicts(state, cm.Groups[1].Value);
            }

            await WriteJsonAsync(context, 200, payload);
            return true;
        }

        Match tm = TimelineRoute().Match(rel);
        if (tm.Success && HttpMethods.IsGet(method))
        {
            DateOnly? from = DateOnly.TryParse(context.Request.Query["from"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsedFrom) ? parsedFrom : null;
            int? days = int.TryParse(context.Request.Query["days"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDays) ? parsedDays : null;
            Queries.Schedule.TimelineResponse payload;
            lock (state.SyncRoot)
            {
                payload = DemoSchedulingHandler.GetTimeline(state, tm.Groups[1].Value, from, days, now);
            }

            await WriteJsonAsync(context, 200, payload);
            return true;
        }

        Match dm = DashboardRoute().Match(rel);
        if (dm.Success && HttpMethods.IsGet(method))
        {
            Queries.Dashboard.DashboardResponse payload;
            lock (state.SyncRoot)
            {
                payload = DemoSchedulingHandler.GetDashboard(state, dm.Groups[1].Value, now);
            }

            await WriteJsonAsync(context, 200, payload);
            return true;
        }

        return false;
    }

    private static bool IsMasterDataWrite(string method, string rel)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return false;
        }

        if (rel.Contains("/unavailabilities", StringComparison.Ordinal))
        {
            return false;
        }

        return rel.StartsWith("/resource-types", StringComparison.Ordinal)
            || rel.StartsWith("/resources", StringComparison.Ordinal)
            || rel.StartsWith("/calendars", StringComparison.Ordinal)
            || rel.StartsWith("/holidays", StringComparison.Ordinal)
            || rel.StartsWith("/products", StringComparison.Ordinal);
    }

    private static List<ResourceViewResponse> ListResources(DemoState state, DateTimeOffset now)
    {
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);
        return state.Resources.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(r =>
        {
            DemoResourceType rt = typeById[r.ResourceTypeId];
            return new ResourceViewResponse
            {
                Id = r.Id,
                Name = r.Name,
                ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                Calendar = new NamedReference { Id = state.Calendar.Id, Name = state.Calendar.Name },
                IsActive = r.IsActive,
                Status = DemoSchedulingHandler.ComputeResourceStatus(state, r.Id, now),
            };
        }).ToList();
    }

    private static ResourceViewResponse GetResource(DemoState state, int resourceId, DateTimeOffset now)
    {
        DemoResource r = EnsureResourceExists(state, resourceId);
        DemoResourceType rt = state.ResourceTypes.First(t => t.Id == r.ResourceTypeId);
        return new ResourceViewResponse
        {
            Id = r.Id,
            Name = r.Name,
            ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
            Calendar = new NamedReference { Id = state.Calendar.Id, Name = state.Calendar.Name },
            IsActive = r.IsActive,
            Status = DemoSchedulingHandler.ComputeResourceStatus(state, r.Id, now),
        };
    }

    private static RoutingResponse GetRouting(DemoState state, int productId)
    {
        if (!state.Products.Any(p => p.Id == productId))
        {
            throw ApiProblemException.NotFound("The product was not found.");
        }

        if (!state.Routings.TryGetValue(productId, out DemoRouting? routing))
        {
            return new RoutingResponse { Stages = [], Dependencies = [] };
        }

        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);
        return new RoutingResponse
        {
            Stages = routing.Stages.OrderBy(s => s.SequenceNo).Select(s => new RoutingStageResponse
            {
                SequenceNo = s.SequenceNo,
                ResourceType = new NamedReference { Id = s.ResourceTypeId, Name = typeById[s.ResourceTypeId].Name },
                SetupMinutes = s.SetupMinutes,
                CycleMinutes = s.CycleMinutes,
                UnitsPerCycle = s.UnitsPerCycle,
            }).ToList(),
            Dependencies = routing.Dependencies.Select(d => new RoutingDependencyResponse
            {
                PredecessorSequenceNo = d.PredecessorSequenceNo,
                SuccessorSequenceNo = d.SuccessorSequenceNo,
                MinLagMinutes = d.MinLagMinutes,
            }).ToList(),
        };
    }

    private static UnavailabilityResponse CreateUnavailability(DemoState state, int resourceId, UnavailabilityRequest request)
    {
        EnsureResourceExists(state, resourceId);
        (UnavailabilityKind kind, DateTimeOffset start, DateTimeOffset? end, string? reason) = ValidateUnavailability(request);
        DemoUnavailability created = new()
        {
            Id = state.NextUnavailabilityId++,
            ResourceId = resourceId,
            Kind = kind,
            Start = start,
            End = end,
            Reason = reason,
        };
        state.Unavailabilities.Add(created);
        return ToUnavailabilityResponse(created);
    }

    private static UnavailabilityResponse UpdateUnavailability(DemoState state, int resourceId, int id, UnavailabilityRequest request)
    {
        EnsureResourceExists(state, resourceId);
        DemoUnavailability existing = state.Unavailabilities.FirstOrDefault(u => u.Id == id && u.ResourceId == resourceId)
            ?? throw ApiProblemException.NotFound("The unavailability was not found.");
        (UnavailabilityKind kind, DateTimeOffset start, DateTimeOffset? end, string? reason) = ValidateUnavailability(request);
        existing.Kind = kind;
        existing.Start = start;
        existing.End = end;
        existing.Reason = reason;
        return ToUnavailabilityResponse(existing);
    }

    private static void DeleteUnavailability(DemoState state, int resourceId, int id)
    {
        EnsureResourceExists(state, resourceId);
        DemoUnavailability existing = state.Unavailabilities.FirstOrDefault(u => u.Id == id && u.ResourceId == resourceId)
            ?? throw ApiProblemException.NotFound("The unavailability was not found.");
        state.Unavailabilities.Remove(existing);
    }

    private static (UnavailabilityKind kind, DateTimeOffset start, DateTimeOffset? end, string? reason) ValidateUnavailability(UnavailabilityRequest request)
    {
        if (request.Kind is not { } kind || request.Start is not { } rawStart)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["start"] = ["Kind and start time are required."],
            });
        }

        DateTimeOffset start = DemoSchedulingHandler.EnsureWholeMinute(rawStart, "start");
        DateTimeOffset? end = request.End is { } rawEnd ? DemoSchedulingHandler.EnsureWholeMinute(rawEnd, "end") : null;
        if (kind == UnavailabilityKind.Planned && end is null)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["end"] = ["Planned maintenance requires an end time."],
            });
        }

        if (end is { } e && e <= start)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["end"] = ["End time must be after start time."],
            });
        }

        string? reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        return (kind, start, end, reason);
    }

    private static OrderPageResponse ListOrders(DemoState state, IQueryCollection query, DateTimeOffset now)
    {
        int page = int.TryParse(query["page"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : 1;
        int pageSize = int.TryParse(query["pageSize"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ps) ? ps : 50;
        string? search = query["search"].FirstOrDefault();
        string? customer = query["customer"].FirstOrDefault();
        bool? late = bool.TryParse(query["late"], out bool l) ? l : null;
        DateOnly? dueFrom = DateOnly.TryParse(query["dueFrom"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly df) ? df : null;
        DateOnly? dueTo = DateOnly.TryParse(query["dueTo"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly dt) ? dt : null;
        HashSet<string> statusFilter = query["status"].Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> priorityFilter = query["priority"].Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? sort = query["sort"].FirstOrDefault();

        Dictionary<int, DemoProduct> prodById = state.Products.ToDictionary(pr => pr.Id);
        IEnumerable<OrderSummaryResponse> items = state.Orders
            .Where(o => o.DeletedAt is null)
            .Select(o =>
            {
                DemoProduct prod = prodById[o.ProductId];
                return new OrderSummaryResponse
                {
                    Id = o.Id,
                    OrderNo = o.OrderNo,
                    CustomerName = o.CustomerName,
                    Product = new ProductReference { Id = prod.Id, Code = prod.Code, Name = prod.Name },
                    Quantity = o.Quantity,
                    DueDate = o.DueDate,
                    Priority = o.Priority,
                    CreatedAt = o.CreatedAt,
                    CancelledAt = o.CancelledAt,
                    Status = DemoSchedulingHandler.ComputeOrderStatus(state, o, DemoState.LiveVersionId),
                    IsLate = DemoSchedulingHandler.ComputeOrderLate(state, o, DemoState.LiveVersionId, now),
                };
            });

        if (!string.IsNullOrWhiteSpace(search))
        {
            string s = search.Trim();
            items = items.Where(o =>
                o.OrderNo.Contains(s, StringComparison.OrdinalIgnoreCase)
                || o.CustomerName.Contains(s, StringComparison.OrdinalIgnoreCase)
                || o.Product.Code.Contains(s, StringComparison.OrdinalIgnoreCase)
                || o.Product.Name.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(customer))
        {
            string c = customer.Trim();
            items = items.Where(o => o.CustomerName.Contains(c, StringComparison.OrdinalIgnoreCase));
        }

        if (statusFilter.Count > 0)
        {
            items = items.Where(o => statusFilter.Contains(o.Status.ToString()));
        }

        if (priorityFilter.Count > 0)
        {
            items = items.Where(o => priorityFilter.Contains(o.Priority.ToString()));
        }

        if (late is { } lateVal)
        {
            items = items.Where(o => o.IsLate == lateVal);
        }

        if (dueFrom is { } dfVal)
        {
            items = items.Where(o => o.DueDate >= dfVal);
        }

        if (dueTo is { } dtVal)
        {
            items = items.Where(o => o.DueDate <= dtVal);
        }

        items = sort switch
        {
            "-orderNo" => items.OrderByDescending(o => o.OrderNo, StringComparer.OrdinalIgnoreCase),
            "orderNo" => items.OrderBy(o => o.OrderNo, StringComparer.OrdinalIgnoreCase),
            "-customerName" => items.OrderByDescending(o => o.CustomerName, StringComparer.OrdinalIgnoreCase),
            "customerName" => items.OrderBy(o => o.CustomerName, StringComparer.OrdinalIgnoreCase),
            "-priority" => items.OrderByDescending(o => o.Priority),
            "priority" => items.OrderBy(o => o.Priority),
            "-dueDate" => items.OrderByDescending(o => o.DueDate),
            "-createdAt" => items.OrderByDescending(o => o.CreatedAt),
            "createdAt" => items.OrderBy(o => o.CreatedAt),
            _ => items.OrderBy(o => o.DueDate).ThenBy(o => o.OrderNo, StringComparer.OrdinalIgnoreCase),
        };

        List<OrderSummaryResponse> list = items.ToList();
        int safePage = Math.Max(1, page);
        int safeSize = Math.Clamp(pageSize, 1, 200);
        return new OrderPageResponse
        {
            Items = list.Skip((safePage - 1) * safeSize).Take(safeSize).ToList(),
            Page = safePage,
            PageSize = safeSize,
            TotalCount = list.Count,
        };
    }

    private static OrderCreatedResponse CreateOrder(DemoState state, OrderRequest request, DateTimeOffset now)
    {
        string orderNo = request.OrderNo.Trim();
        string customer = request.CustomerName.Trim();
        if (string.IsNullOrEmpty(orderNo) || string.IsNullOrEmpty(customer) || request.ProductId is not { } productId || request.Quantity is not { } qty || qty < 1 || request.DueDate is not { } dueDate)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["orderNo"] = ["Order number, customer, product, quantity, and due date are required."],
            });
        }

        if (state.Orders.Any(o => o.DeletedAt is null && string.Equals(o.OrderNo, orderNo, StringComparison.OrdinalIgnoreCase)))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.ConflictDuplicate, $"An order with number '{orderNo}' already exists.");
        }

        if (!state.Products.Any(p => p.Id == productId))
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["productId"] = ["The selected product was not found."],
            });
        }

        if (!state.Routings.TryGetValue(productId, out DemoRouting? routing) || routing.Stages.Count == 0)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["productId"] = ["The selected product has no routing."],
            });
        }

        DemoOrder order = new()
        {
            Id = state.NextOrderId++,
            OrderNo = orderNo,
            CustomerName = customer,
            ProductId = productId,
            Quantity = qty,
            DueDate = dueDate,
            Priority = request.Priority ?? OrderPriority.Normal,
            CreatedAt = DemoSchedulingHandler.FloorToMinute(now),
        };
        state.Orders.Add(order);
        GenerateOperationsAndLots(state, order, routing);
        return new OrderCreatedResponse { Id = order.Id };
    }

    private static void UpdateOrder(DemoState state, int orderId, OrderRequest request)
    {
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");
        if (order.CancelledAt is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderCancelled, "A cancelled order cannot be edited.");
        }

        string orderNo = request.OrderNo.Trim();
        if (state.Orders.Any(o => o.Id != order.Id && o.DeletedAt is null && string.Equals(o.OrderNo, orderNo, StringComparison.OrdinalIgnoreCase)))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.ConflictDuplicate, $"An order with number '{orderNo}' already exists.");
        }

        bool productOrQtyChanged = (request.ProductId is { } pid && pid != order.ProductId) || (request.Quantity is { } q && q != order.Quantity);
        if (productOrQtyChanged)
        {
            HashSet<int> opIds = state.Operations.Where(o => o.OrderId == order.Id).Select(o => o.Id).ToHashSet();
            HashSet<int> lotIds = state.Lots.Where(l => opIds.Contains(l.OperationId)).Select(l => l.Id).ToHashSet();
            if (state.Placements.Any(p => lotIds.Contains(p.LotId)) || state.LotProgress.Keys.Any(lotIds.Contains))
            {
                throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderLocked, "Product and quantity cannot change once any lot is placed or started.");
            }

            int newProductId = request.ProductId ?? order.ProductId;
            if (!state.Routings.TryGetValue(newProductId, out DemoRouting? routing) || routing.Stages.Count == 0)
            {
                throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["productId"] = ["The selected product has no routing."],
                });
            }

            order.ProductId = newProductId;
            order.Quantity = request.Quantity ?? order.Quantity;
            state.OperationDependencies.RemoveAll(d => d.OrderId == order.Id);
            state.Lots.RemoveAll(l => opIds.Contains(l.OperationId));
            state.Operations.RemoveAll(o => o.OrderId == order.Id);
            GenerateOperationsAndLots(state, order, routing);
        }

        order.OrderNo = orderNo;
        order.CustomerName = request.CustomerName.Trim();
        order.DueDate = request.DueDate ?? order.DueDate;
        order.Priority = request.Priority ?? order.Priority;
    }

    private static void DeleteOrder(DemoState state, int orderId, DateTimeOffset now)
    {
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");
        HashSet<int> opIds = state.Operations.Where(o => o.OrderId == order.Id).Select(o => o.Id).ToHashSet();
        HashSet<int> lotIds = state.Lots.Where(l => opIds.Contains(l.OperationId)).Select(l => l.Id).ToHashSet();
        if (order.CancelledAt is not null || state.Placements.Any(p => lotIds.Contains(p.LotId)) || state.LotProgress.Keys.Any(lotIds.Contains))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderNotDeletable, "Only pending orders without placements or progress can be deleted.");
        }

        order.DeletedAt = now;
    }

    private static void CancelOrder(DemoState state, int orderId, DateTimeOffset now)
    {
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");
        if (order.CancelledAt is not null)
        {
            return;
        }

        HashSet<int> opIds = state.Operations.Where(o => o.OrderId == order.Id).Select(o => o.Id).ToHashSet();
        HashSet<int> lotIds = state.Lots.Where(l => opIds.Contains(l.OperationId)).Select(l => l.Id).ToHashSet();
        if (lotIds.Any(id => state.LotProgress.TryGetValue(id, out DemoLotProgress? prog) && prog.ActualEnd is null))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderLotInProgress, "Cannot cancel an order with a lot in progress.");
        }

        order.CancelledAt = DemoSchedulingHandler.FloorToMinute(now);
        state.Placements.RemoveAll(p => lotIds.Contains(p.LotId) && !state.LotProgress.ContainsKey(p.LotId));
    }

    private static OrderResponse GetOrder(DemoState state, int orderId, DateTimeOffset now)
    {
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");
        DemoProduct prod = state.Products.First(p => p.Id == order.ProductId);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);
        Dictionary<int, DemoResource> resById = state.Resources.ToDictionary(r => r.Id);
        List<DemoOperation> ops = state.Operations.Where(o => o.OrderId == order.Id).OrderBy(o => o.SequenceNo).ToList();
        Dictionary<int, int> seqByOpId = ops.ToDictionary(o => o.Id, o => o.SequenceNo);
        Dictionary<int, DemoPlacement> livePlacements = state.Placements.Where(p => p.VersionId == DemoState.LiveVersionId).ToDictionary(p => p.LotId);

        int completedQty = 0;
        int totalQty = 0;
        bool hasUnplacedLot = false;

        List<OperationResponse> opResponses = ops.Select(op =>
        {
            DemoResourceType rt = typeById[op.ResourceTypeId];
            List<LotResponse> lotResponses = state.Lots.Where(l => l.OperationId == op.Id).OrderBy(l => l.LotNo).Select(l =>
            {
                livePlacements.TryGetValue(l.Id, out DemoPlacement? placement);
                state.LotProgress.TryGetValue(l.Id, out DemoLotProgress? prog);
                totalQty += l.Quantity;
                if (prog?.ActualEnd is not null)
                {
                    completedQty += l.Quantity;
                }

                if (placement is null && prog is null)
                {
                    hasUnplacedLot = true;
                }

                return new LotResponse
                {
                    Id = l.Id,
                    LotNo = l.LotNo,
                    Quantity = l.Quantity,
                    DurationMinutes = l.DurationMinutes,
                    Status = DemoSchedulingHandler.ComputeLotStatus(state, order, l.Id, placement is not null),
                    Actions = new LotActionsResponse
                    {
                        CanChangePlacement = order.CancelledAt is null && prog is null,
                        CanRecordProgress = order.CancelledAt is null && placement is not null,
                    },
                    Placement = placement is null ? null : new LotPlacementView
                    {
                        Resource = new NamedReference { Id = placement.ResourceId, Name = resById[placement.ResourceId].Name },
                        PlannedStart = placement.PlannedStart,
                        PlannedEnd = placement.PlannedEnd,
                    },
                    ActualStart = prog?.ActualStart,
                    ActualEnd = prog?.ActualEnd,
                };
            }).ToList();

            return new OperationResponse
            {
                Id = op.Id,
                SequenceNo = op.SequenceNo,
                ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                Quantity = op.Quantity,
                SetupMinutes = op.SetupMinutes,
                CycleMinutes = op.CycleMinutes,
                UnitsPerCycle = op.UnitsPerCycle,
                Lots = lotResponses,
            };
        }).ToList();

        List<OperationDependencyResponse> deps = state.OperationDependencies
            .Where(d => d.OrderId == order.Id && seqByOpId.ContainsKey(d.PredecessorOperationId) && seqByOpId.ContainsKey(d.SuccessorOperationId))
            .Select(d => new OperationDependencyResponse
            {
                PredecessorSequenceNo = seqByOpId[d.PredecessorOperationId],
                SuccessorSequenceNo = seqByOpId[d.SuccessorOperationId],
                MinLagMinutes = d.MinLagMinutes,
            })
            .ToList();

        int pct = totalQty == 0 ? 0 : (int)Math.Floor(completedQty * 100.0 / totalQty);
        return new OrderResponse
        {
            Id = order.Id,
            OrderNo = order.OrderNo,
            CustomerName = order.CustomerName,
            Product = new ProductReference { Id = prod.Id, Code = prod.Code, Name = prod.Name },
            Quantity = order.Quantity,
            DueDate = order.DueDate,
            Priority = order.Priority,
            CreatedAt = order.CreatedAt,
            CancelledAt = order.CancelledAt,
            Status = DemoSchedulingHandler.ComputeOrderStatus(state, order, DemoState.LiveVersionId),
            IsLate = DemoSchedulingHandler.ComputeOrderLate(state, order, DemoState.LiveVersionId, now),
            Progress = new OrderProgressResponse { CompletedQuantity = completedQty, TotalQuantity = totalQty, PercentComplete = pct },
            Actions = new OrderActionsResponse { CanScheduleAsap = order.CancelledAt is null && hasUnplacedLot },
            Operations = opResponses,
            Dependencies = deps,
        };
    }

    private static LotProgressResponse RecordProgress(DemoState state, int lotId, LotProgressRequest request, DateTimeOffset now)
    {
        DemoLot lot = state.Lots.FirstOrDefault(l => l.Id == lotId)
            ?? throw ApiProblemException.NotFound("The lot was not found.");
        DemoOperation op = state.Operations.First(o => o.Id == lot.OperationId);
        DemoOrder order = state.Orders.First(o => o.Id == op.OrderId && o.DeletedAt is null);
        if (order.CancelledAt is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderCancelled, "Cannot record progress on a cancelled order.");
        }

        if (!state.Placements.Any(p => p.VersionId == DemoState.LiveVersionId && p.LotId == lot.Id))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.ProgressNotPlaced, "A lot must be placed in the live schedule before recording progress.");
        }

        if (request.ActualStart is not { } rawStart)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["actualStart"] = ["Actual start is required."],
            });
        }

        DateTimeOffset start = DemoSchedulingHandler.EnsureWholeMinute(rawStart, "actualStart");
        DateTimeOffset? end = request.ActualEnd is { } rawEnd ? DemoSchedulingHandler.EnsureWholeMinute(rawEnd, "actualEnd") : null;
        DateTimeOffset maxNow = DemoSchedulingHandler.FloorToMinute(now);
        if (start > maxNow)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["actualStart"] = ["Actual start cannot be in the future."],
            });
        }

        if (end is { } e)
        {
            if (e > maxNow)
            {
                throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["actualEnd"] = ["Actual end cannot be in the future."],
                });
            }

            if (e <= start)
            {
                throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["actualEnd"] = ["Actual end must be after actual start."],
                });
            }
        }

        DemoLotProgress progress = new() { LotId = lot.Id, ActualStart = start, ActualEnd = end };
        state.LotProgress[lot.Id] = progress;
        return new LotProgressResponse { LotId = progress.LotId, ActualStart = progress.ActualStart, ActualEnd = progress.ActualEnd };
    }

    private static void ClearProgress(DemoState state, int lotId)
    {
        if (!state.Lots.Any(l => l.Id == lotId))
        {
            throw ApiProblemException.NotFound("The lot was not found.");
        }

        state.LotProgress.Remove(lotId);
    }

    private static void GenerateOperationsAndLots(DemoState state, DemoOrder order, DemoRouting routing)
    {
        Dictionary<int, int> opBySeq = [];
        foreach (DemoRoutingStage stage in routing.Stages.OrderBy(s => s.SequenceNo))
        {
            int opId = state.NextOperationId++;
            opBySeq[stage.SequenceNo] = opId;
            state.Operations.Add(new DemoOperation
            {
                Id = opId,
                OrderId = order.Id,
                SequenceNo = stage.SequenceNo,
                ResourceTypeId = stage.ResourceTypeId,
                Quantity = order.Quantity,
                SetupMinutes = stage.SetupMinutes,
                CycleMinutes = stage.CycleMinutes,
                UnitsPerCycle = stage.UnitsPerCycle,
            });
            state.Lots.Add(new DemoLot
            {
                Id = state.NextLotId++,
                OperationId = opId,
                LotNo = 1,
                Quantity = order.Quantity,
                DurationMinutes = checked((int)LotDuration.Minutes(stage.SetupMinutes, stage.CycleMinutes, stage.UnitsPerCycle, order.Quantity)),
            });
        }

        foreach (DemoRoutingDependency dep in routing.Dependencies)
        {
            state.OperationDependencies.Add(new DemoOperationDependency(
                order.Id,
                opBySeq[dep.PredecessorSequenceNo],
                opBySeq[dep.SuccessorSequenceNo],
                dep.MinLagMinutes));
        }
    }

    private static DemoResource EnsureResourceExists(DemoState state, int resourceId) =>
        state.Resources.FirstOrDefault(r => r.Id == resourceId)
        ?? throw ApiProblemException.NotFound("The machine was not found.");

    private static UnavailabilityResponse ToUnavailabilityResponse(DemoUnavailability u) => new()
    {
        Id = u.Id,
        ResourceId = u.ResourceId,
        Kind = u.Kind,
        Start = u.Start,
        End = u.End,
        Reason = u.Reason,
    };

    private async Task<T> ReadJsonAsync<T>(HttpContext context)
    {
        T? value = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, _jsonOptions, context.RequestAborted);
        return value ?? throw ApiProblemException.Rejected(StatusCodes.Status400BadRequest, ProblemCodes.RequestMalformed, "The request body is missing or invalid.");
    }

    private async Task WriteJsonAsync<T>(HttpContext context, int statusCode, T payload)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, payload, _jsonOptions, context.RequestAborted);
    }

    private static bool MatchInt(Regex regex, string input, out int id)
    {
        Match m = regex.Match(input);
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
        {
            return true;
        }

        id = 0;
        return false;
    }

    private static bool MatchTwoInts(Regex regex, string input, out int first, out int second)
    {
        Match m = regex.Match(input);
        if (m.Success
            && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out first)
            && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out second))
        {
            return true;
        }

        first = 0;
        second = 0;
        return false;
    }

    [GeneratedRegex(@"^/resources/(\d+)$")]
    private static partial Regex ResourceRoute();

    [GeneratedRegex(@"^/products/(\d+)/routing$")]
    private static partial Regex ProductRoutingRoute();

    [GeneratedRegex(@"^/resources/(\d+)/unavailabilities$")]
    private static partial Regex UnavailabilitiesRoute();

    [GeneratedRegex(@"^/resources/(\d+)/unavailabilities/(\d+)$")]
    private static partial Regex UnavailabilityItemRoute();

    [GeneratedRegex(@"^/orders/(\d+)$")]
    private static partial Regex OrderItemRoute();

    [GeneratedRegex(@"^/orders/(\d+)/cancel$")]
    private static partial Regex OrderCancelRoute();

    [GeneratedRegex(@"^/lots/(\d+)/progress$")]
    private static partial Regex LotProgressRoute();

    [GeneratedRegex(@"^/versions/(\d+)$")]
    private static partial Regex VersionItemRoute();

    [GeneratedRegex(@"^/versions/(\d+)/diff$")]
    private static partial Regex VersionDiffRoute();

    [GeneratedRegex(@"^/versions/(\d+)/publish$")]
    private static partial Regex VersionPublishRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/lots/(\d+)/placement$")]
    private static partial Regex PlacementRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/lots/(\d+)/placement/preview$")]
    private static partial Regex PlacementPreviewRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/lots/(\d+)/earliest-slot$")]
    private static partial Regex EarliestSlotRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/orders/(\d+)/asap-proposal$")]
    private static partial Regex AsapProposalRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/orders/(\d+)/asap-proposal/commit$")]
    private static partial Regex AsapCommitRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/unscheduled-lots$")]
    private static partial Regex UnscheduledLotsRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/conflicts$")]
    private static partial Regex ConflictsRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/timeline$")]
    private static partial Regex TimelineRoute();

    [GeneratedRegex(@"^/versions/([^/]+)/dashboard$")]
    private static partial Regex DashboardRoute();
}
