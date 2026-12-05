using System;
using System.Collections.Generic;

namespace Contour4.NativeRaid;

// One result per actor keeps duplicates idempotent while a new request supersedes the old one.
internal sealed class CoopPortalHost<TPlan, TResult> where TPlan : class where TResult : class
{
    private readonly Dictionary<int, Reservation> latest = new();
    internal IEnumerable<Reservation> Reservations => latest.Values;

    internal Reservation Prepare(int actor, int token, int ticket, Func<TPlan> validate)
    {
        if (latest.TryGetValue(actor, out var last) && token <= last.Token)
            return token == last.Token ? last : null;
        var next = new Reservation(token, ticket, validate());
        latest[actor] = next;
        return next;
    }

    internal void Expire(Func<TPlan, bool> mayRemain)
    {
        foreach (var reservation in latest.Values)
            if (reservation.Plan is { } plan && !mayRemain(plan)) reservation.Plan = null;
    }

    internal Reservation Confirm(int actor, int token, int ticket, Func<TPlan, TResult> commit)
    {
        if (!latest.TryGetValue(actor, out var match) || match.Token != token || match.Ticket != ticket)
            return null;
        var plan = match.Plan;
        if (plan != null)
        {
            match.Plan = null;
            match.Result = commit(plan);
        }
        return match;
    }

    internal Reservation Cancel(int actor, int token)
    {
        if (latest.TryGetValue(actor, out var last) && token <= last.Token)
        {
            if (token != last.Token) return null;
            last.Plan = null;
            return last;
        }
        var rejected = new Reservation(token, 0, null);
        latest[actor] = rejected;
        return rejected;
    }

    internal void Clear() => latest.Clear();

    internal sealed class Reservation(int token, int ticket, TPlan plan)
    {
        internal readonly int Token = token, Ticket = ticket;
        internal TPlan Plan = plan;
        internal TResult Result;
    }
}
