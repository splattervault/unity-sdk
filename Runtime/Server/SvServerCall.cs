using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    /// <summary>What one call of an operation sends: its path values, query, body and the options of this call.</summary>
    internal sealed class SvServerCall
    {
        /// <summary>The value of each <c>{name}</c> placeholder of the operation's path (each one escaped when filled).</summary>
        public IDictionary<string, string> Path { get; set; }

        /// <summary>The query, in this order; entries whose value is null are left out.</summary>
        public IList<KeyValuePair<string, string>> Query { get; set; }

        /// <summary>The JSON body, or null for none.</summary>
        public JToken Body { get; set; }

        /// <summary>
        /// A store change's <c>Idempotency-Key</c> (1-128 visible ASCII characters); null makes a new one for this call,
        /// sent with every attempt of it. Only operations of <see cref="SvRetryMode.IdempotencyKey"/> take one.
        /// </summary>
        public string IdempotencyKey { get; set; }

        /// <summary>
        /// Checks a 2xx answer's JSON (null when the body was empty): returns null when it is the call's answer, else why not
        /// (for example "is empty"). A refusal is <c>invalid_response</c> with the request's id, attempts, method, path and real
        /// status, and <see cref="SvApiException.IsOutcomeUnknown"/> on a write. Null: no check.
        /// </summary>
        public Func<JToken, string> Validate { get; set; }

        /// <summary>For a <see cref="SvServerOperation.KeyOptional"/> public operation: send the API key with this call.</summary>
        public bool WithKey { get; set; }

        /// <summary>For an <see cref="SvRetryMode.IfVersion"/> operation: every op of the body carries <c>ifVersion</c>.</summary>
        public bool EveryOpHasIfVersion { get; set; }

        /// <summary>This call's timeout per send, overriding the client's and the operation's.</summary>
        public TimeSpan? Timeout { get; set; }
    }
}
