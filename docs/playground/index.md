# Playground

Verify a customer proof in your browser. Nothing is uploaded: the files stay on your device, and the page makes no request unless you enter a chain endpoint.

<noscript><p>The playground needs JavaScript. You can use <code>pob verify proof</code> instead.</p></noscript>

<form id="verify-form">
<p><button type="button" id="load-sample" class="btn btn-primary">Load the demo sample</button> It is an invented customer of the healthy demo.</p>
<fieldset>
<legend>Files</legend>
<p><label for="proof">Proof (<code>proof.json</code>)</label> <input type="file" id="proof" class="form-control" accept=".json,application/json"></p>
<p><label for="statement">Statement (<code>statements/{seq}.jws</code>)</label> <input type="file" id="statement" class="form-control" accept=".jws"></p>
<p><label for="checkpoint">Checkpoint of the same day (<code>checkpoints/{seq}.jws</code>)</label> <input type="file" id="checkpoint" class="form-control" accept=".jws"></p>
<p><label for="program">Program (<code>program.public.json</code>)</label> <input type="file" id="program" class="form-control" accept=".json,application/json"></p>
<p><label for="fintech">The fintech's keys (<code>fintech.jwks.json</code>)</label> <input type="file" id="fintech" class="form-control" accept=".json,application/json"></p>
<p><label for="bank">The bank's keys, from the bank's own address (<code>bank.jwks.json</code>)</label> <input type="file" id="bank" class="form-control" accept=".json,application/json"></p>
<p><label for="cosignatures">Witness co-signatures, if any</label> <input type="file" id="cosignatures" class="form-control" accept=".jws" multiple></p>
</fieldset>
<fieldset>
<legend>You</legend>
<p><label for="customer">Your customer reference, as you know it</label> <input type="text" id="customer" class="form-control" autocomplete="off" spellcheck="false" required></p>
<p><label for="quorum">How many witnesses are needed</label> <input type="number" id="quorum" class="form-control" min="0" max="100" value="0"></p>
<p><label for="now">Time of the check (empty for now)</label> <input type="text" id="now" class="form-control" placeholder="2026-01-16T07:30:00-05:00" autocomplete="off"></p>
</fieldset>
<fieldset>
<legend>Chain (optional)</legend>
<p><label for="rpc">Chain endpoint</label> <input type="url" id="rpc" class="form-control" placeholder="https://sepolia.base.org" autocomplete="off"></p>
<p><label for="registry">Registry address</label> <input type="text" id="registry" class="form-control" placeholder="0x..." autocomplete="off" spellcheck="false"></p>
</fieldset>
<p><button type="submit" class="btn btn-primary">Verify</button></p>
</form>

<div id="result" role="status"></div>

<script type="module" src="playground.js"></script>

The page uses the same `pob-verify` library as the sample app. Its reports equal those of the .NET verifier on every [test vector](../reference/vectors.md).
