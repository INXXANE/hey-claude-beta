// Takes logs from the Hey Claude apps and files each one as an issue in the private repository, so that the apps
// need no key. Runs as a Cloudflare Worker. Its only setting is the secret GITHUB_KEY: a fine-grained GitHub key
// for this one repository with "Issues: read and write".
//
// Anybody can find this address in the app, so it only ever writes, never reads anything back to the caller,
// and it stops at a number of logs per hour.

const REPOSITORY = "INXXANE/hey-claude";
const LONGEST = 60_000; // characters; GitHub takes 65,536 in one issue
const LONGEST_WHY = 2_000;
const PER_HOUR = 30;
const TITLE = "Log: ";

export default {
  async fetch(request, env) {
    try {
      if (request.method === "GET") return await ready(env);
      if (request.method !== "POST") return answer(405, "Only logs are taken here.");
      return await file(request, env);
    } catch (e) {
      console.error(e);
      return answer(502, "GitHub can't be reached.");
    }
  },
};

/** For looking in a browser whether the setup is right. */
async function ready(env) {
  if (!env.GITHUB_KEY) return answer(500, "Not ready: the secret GITHUB_KEY is missing.");
  const repository = await github(env, "GET", "");
  if (!repository.ok) return answer(500, "Not ready: GitHub doesn't accept the key for the repository.");
  if (!(await repository.json()).private) return answer(500, "Not ready: the repository isn't private.");
  if (!(await github(env, "GET", "/issues?per_page=1")).ok) return answer(500, "Not ready: the key can't read issues.");
  return answer(200, "Ready. Logs can be sent.");
}

async function file(request, env) {
  if (!env.GITHUB_KEY) return answer(500, "The relay isn't set up.");
  // A character takes up to 4 bytes.
  if (Number(request.headers.get("content-length") ?? Infinity) > (LONGEST + LONGEST_WHY) * 4 + 1000) return answer(413, "Too long.");
  let sent;
  try {
    sent = await request.json();
  } catch {
    return answer(400, "Not a log.");
  }
  // What went wrong, in the words of the user. May be left out.
  const { app, version, log, why = "" } = sent ?? {};
  if (!["phone", "laptop"].includes(app) || !/^\d{1,4}(\.\d{1,4}){1,3}$/.test(version) || typeof log !== "string" || !log.trim() || typeof why !== "string") {
    return answer(400, "Not a log.");
  }
  if (log.length > LONGEST || why.length > LONGEST_WHY) return answer(413, "Too long.");

  // Logs must never land where everybody can read them, not even if the repository is made public one day.
  const repository = await github(env, "GET", "");
  if (!repository.ok || !(await repository.json()).private) return answer(502, "The logs can't be stored right now.");

  const hourAgo = Date.now() - 3_600_000;
  const recent = await github(env, "GET", "/issues?state=all&sort=created&direction=desc&per_page=100");
  if (!recent.ok) return answer(502, "The logs can't be stored right now.");
  const lately = (await recent.json()).filter((i) => i.title.startsWith(TITLE) && Date.parse(i.created_at) > hourAgo);
  if (lately.length >= PER_HOUR) return answer(429, "Too many logs right now. Try again in an hour.");

  const body = (why.trim() ? block(why.trim()) + "\n\n" : "") + block(log);
  const made = await github(env, "POST", "/issues", { title: `${TITLE}${app} ${version}`, body });
  if (!made.ok) return answer(502, "The logs can't be stored right now.");
  return answer(201, String((await made.json()).number));
}

/** As a block of code nothing in it can be a link, a picture or a mention. */
function block(text) {
  return "```\n" + text.replaceAll("```", "'''") + "\n```";
}

function github(env, method, path, body) {
  return fetch(`https://api.github.com/repos/${REPOSITORY}${path}`, {
    method,
    redirect: "manual",
    headers: {
      Authorization: `Bearer ${env.GITHUB_KEY}`,
      Accept: "application/vnd.github+json",
      "User-Agent": "HeyClaude",
    },
    body: body && JSON.stringify(body),
  });
}

function answer(status, text) {
  return new Response(text, { status, headers: { "Content-Type": "text/plain; charset=utf-8", "Cache-Control": "no-store" } });
}
