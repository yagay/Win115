using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Win115.Helpers
{
    // Existing call sites are retained, but arbitrary messages are never stored:
    // old raw logs may contain private request data and are not included in exports.
    public static class LogHelper
    {
        public static Task Error(string trace,[CallerMemberName]string member=""){DiagnosticJournal.Record("legacy_error","other","error",member:member);return Task.CompletedTask;}
        public static Task Error(Exception err,[CallerMemberName]string member=""){DiagnosticJournal.Record("legacy_error","other","error",exception:err,member:member);return Task.CompletedTask;}
        public static Task Trace(string trace,[CallerMemberName]string member=""){DiagnosticJournal.Record("legacy_trace","other",member:member);return Task.CompletedTask;}
        public static Task Trace(Exception err,[CallerMemberName]string member=""){DiagnosticJournal.Record("legacy_trace","other",exception:err,member:member);return Task.CompletedTask;}
    }
}
