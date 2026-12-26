using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Banking.Web.Realtime;

[Authorize]
public sealed class FedFundsMarketHub : Hub { }
