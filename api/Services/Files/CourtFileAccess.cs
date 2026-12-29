using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Scv.Core.Exceptions;

namespace Scv.Api.Services.Files
{
    /// <summary>
    /// Centralized court-level authorization policy for court-file retrieval.
    /// Supreme Court (S) and Court of Appeal (A) files are denied; Provincial (P) and omitted/unrecognized
    /// court levels are allowed (omitted values deserialize to P on the generated client models).
    /// </summary>
    public static class CourtFileAccess
    {
        public const string DeniedMessage = "Access to Supreme Court and Court of Appeal files is not permitted.";

        // When several retrievals fail in parallel, preserve any confirmed court-file denial.
        internal static void RethrowDenial(AggregateException exception)
        {
            var denial = exception?.Flatten().InnerExceptions.OfType<CourtFileDeniedException>().FirstOrDefault();
            if (denial != null)
                ExceptionDispatchInfo.Throw(denial);
        }

        public static bool IsAllowed(CourtLevelCd? courtLevel) =>
            courtLevel is not (CourtLevelCd.S or CourtLevelCd.A);

        public static void EnsureAllowed(CourtLevelCd? courtLevel)
        {
            if (!IsAllowed(courtLevel))
            {
                throw new CourtFileDeniedException();
            }
        }

        // Only S selects Supreme Court report content. Other selectors retain upstream handling.
        internal static void EnsureRecordOfProceedingsSelectorAllowed(CourtLevelCd courtLevel)
        {
            if (courtLevel == CourtLevelCd.S)
                throw new CourtFileDeniedException();
        }

        /// <summary>
        /// Retrieves a court-file resource and authorizes it before returning it to the caller.
        /// Authorization runs on every call, outside any caching performed by <paramref name="retrieve"/>,
        /// so cached prohibited files are still denied. A null result is returned unchanged.
        /// </summary>
        public static async Task<T> GetAuthorizedAsync<T>(Func<Task<T>> retrieve, Func<T, CourtLevelCd?> getCourtLevel)
            where T : class
        {
            ArgumentNullException.ThrowIfNull(retrieve);
            ArgumentNullException.ThrowIfNull(getCourtLevel);

            var result = await retrieve();
            if (result != null)
            {
                EnsureAllowed(getCourtLevel(result));
            }

            return result;
        }

        public static CourtLevelCd? ToCourtLevel(CivilFileDetailResponseCourtLevelCd courtLevel) =>
            courtLevel switch
            {
                CivilFileDetailResponseCourtLevelCd.P => CourtLevelCd.P,
                CivilFileDetailResponseCourtLevelCd.S => CourtLevelCd.S,
                CivilFileDetailResponseCourtLevelCd.A => CourtLevelCd.A,
                _ => null
            };

        public static CourtLevelCd? ToCourtLevel(CriminalFileDetailResponseCourtLevelCd courtLevel) =>
            courtLevel switch
            {
                CriminalFileDetailResponseCourtLevelCd.P => CourtLevelCd.P,
                CriminalFileDetailResponseCourtLevelCd.S => CourtLevelCd.S,
                CriminalFileDetailResponseCourtLevelCd.A => CourtLevelCd.A,
                _ => null
            };

        public static CourtLevelCd? ToCourtLevel(string courtLevel) =>
            courtLevel?.Trim().ToUpperInvariant() switch
            {
                "P" => CourtLevelCd.P,
                "S" => CourtLevelCd.S,
                "A" => CourtLevelCd.A,
                _ => null
            };

        /// <summary>
        /// Removes Supreme Court and Court of Appeal rows from a file search response.
        /// Upstream metadata (RecCount, response code/message) is left unchanged.
        /// </summary>
        public static FileSearchResponse ExcludeProhibitedFiles(FileSearchResponse response)
        {
            if (response?.FileDetail == null)
            {
                return response;
            }

            response.FileDetail = response.FileDetail
                .Where(fd => fd == null || IsAllowed(fd.CourtLevelCd))
                .ToList();

            return response;
        }
    }

    internal sealed class CourtFileDeniedException() : NotAuthorizedException(CourtFileAccess.DeniedMessage)
    {
    }
}
