using System;
using System.Drawing;

namespace KerkenezTicket.Models
{
    public enum TicketStatus
    {
        Draft,
        Backlog,
        Todo,
        Doing,
        Done,
        Killed
    }

    public static class TicketStatusExtensions
    {
        public static string ToKey(this TicketStatus status) => status switch
        {
            TicketStatus.Draft => "draft",
            TicketStatus.Backlog => "backlog",
            TicketStatus.Todo => "todo",
            TicketStatus.Doing => "doing",
            TicketStatus.Done => "done",
            TicketStatus.Killed => "killed",
            _ => "todo"
        };

        public static string ToDisplayName(this TicketStatus status) => status switch
        {
            TicketStatus.Draft => "Draft",
            TicketStatus.Backlog => "Backlog",
            TicketStatus.Todo => "To Do",
            TicketStatus.Doing => "Doing",
            TicketStatus.Done => "Done",
            TicketStatus.Killed => "Killed",
            _ => status.ToString()
        };

        public static Color GetBadgeColor(this TicketStatus status) => status switch
        {
            TicketStatus.Draft => Color.FromArgb(100, 116, 139),     // Muted Slate
            TicketStatus.Backlog => Color.FromArgb(114, 9, 183),     // Violet / Purple
            TicketStatus.Todo => Color.FromArgb(70, 130, 180),       // Steel Blue
            TicketStatus.Doing => Color.FromArgb(220, 130, 20),      // Amber / Orange
            TicketStatus.Done => Color.FromArgb(40, 167, 69),        // Green
            TicketStatus.Killed => Color.FromArgb(108, 117, 125),    // Gray / Dark slate
            _ => Color.FromArgb(100, 100, 100)
        };

        public static Color GetBadgeBgColor(this TicketStatus status) => status switch
        {
            TicketStatus.Draft => Color.FromArgb(241, 245, 249),
            TicketStatus.Backlog => Color.FromArgb(245, 235, 255),
            TicketStatus.Todo => Color.FromArgb(235, 243, 250),
            TicketStatus.Doing => Color.FromArgb(254, 244, 230),
            TicketStatus.Done => Color.FromArgb(232, 245, 233),
            TicketStatus.Killed => Color.FromArgb(240, 242, 245),
            _ => Color.FromArgb(245, 245, 245)
        };

        public static string GetGlyph(this TicketStatus status) => status switch
        {
            TicketStatus.Draft => "\uE70F",     // Edit / draft pen
            TicketStatus.Backlog => "\uE81C",   // Archive / backlog / clipboard
            TicketStatus.Todo => "\uE71D",      // Circle / task
            TicketStatus.Doing => "\uE768",     // Play / in-progress
            TicketStatus.Done => "\uE73E",      // Checkmark
            TicketStatus.Killed => "\uE711",    // Dismiss / Cross
            _ => "\uE71D"
        };

        public static bool TryParseStatus(string? value, out TicketStatus status)
        {
            status = TicketStatus.Todo;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string normalized = value.Trim().ToLowerInvariant().Replace("-", "").Replace(" ", "").Replace("_", "");
            switch (normalized)
            {
                case "draft":
                case "drafts":
                case "wipdraft":
                    status = TicketStatus.Draft;
                    return true;
                case "backlog":
                case "later":
                case "icebox":
                case "future":
                case "planning":
                    status = TicketStatus.Backlog;
                    return true;
                case "todo":
                case "open":
                case "pending":
                    status = TicketStatus.Todo;
                    return true;
                case "doing":
                case "inprogress":
                case "progress":
                case "active":
                case "working":
                case "wip":
                    status = TicketStatus.Doing;
                    return true;
                case "done":
                case "completed":
                case "resolved":
                case "closed":
                case "finish":
                case "finished":
                    status = TicketStatus.Done;
                    return true;
                case "killed":
                case "kill":
                case "cancelled":
                case "canceled":
                case "dropped":
                case "wontfix":
                case "dead":
                    status = TicketStatus.Killed;
                    return true;
                default:
                    return false;
            }
        }

        public static TicketStatus ParseStatus(string? value)
        {
            return TryParseStatus(value, out var status) ? status : TicketStatus.Todo;
        }
    }
}
