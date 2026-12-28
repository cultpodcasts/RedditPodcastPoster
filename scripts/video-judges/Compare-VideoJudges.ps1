<#
.SYNOPSIS
  Asks Gemini and Grok the same question about each video in videos.csv, for a person to check (#2006).

.DESCRIPTION
  Each model is given only the YouTube link and the question, never the title. Gemini takes the link as video input,
  so it works from the video itself. xAI documents no YouTube video input, so Grok gets the link as text with its
  web search tool; the "basis" column records what each model says it used. Nothing is indexed or written anywhere
  but the output folder.

  Keys are read from .NET user secrets (id cultpodcasts-agent), only for the providers asked for:
    dotnet user-secrets set GeminiApiKey <key> --id cultpodcasts-agent
    dotnet user-secrets set XaiApiKey <key> --id cultpodcasts-agent

  A run can be stopped and started again: a video that a provider and model already answered is not asked again.
  Gemini's free tier takes about 8 hours of YouTube video a day, so 20 videos may need a second day, and Google uses
  free-tier requests to improve its products.

.EXAMPLE
  pwsh ./scripts/video-judges/Compare-VideoJudges.ps1 -DryRun
  pwsh ./scripts/video-judges/Compare-VideoJudges.ps1 -Limit 2
  pwsh ./scripts/video-judges/Compare-VideoJudges.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('Gemini', 'Grok')] [string[]] $Provider = @('Gemini', 'Grok'),
    [string] $GeminiModel = 'gemini-3.8-flash',
    [string] $GrokModel = 'grok-4.7',
    [string] $VideoList = (Join-Path $PSScriptRoot 'videos.csv'),
    [string] $OutDir = (Join-Path $PSScriptRoot 'results'),
    [int] $Limit = 0,
    [switch] $DryRun
)

$ErrorActionPreference = 'Stop'

$DebugPreference = 'SilentlyContinue'

$Question = @'
This video is in Japanese. Answer in English, as one JSON object and nothing else:
{"cult": "yes" | "no" | "unsure", "groups": [{"english": "", "japanese": ""}], "basis": "", "summary": ""}
"cult": is a cult, or a high-control or abusive religious group, a main subject of the video?
"groups": the named groups it discusses, leaving out groups only listed as other episodes to watch. Empty if none.
"basis": what you actually used: "watched or heard the video", "text found online", or "nothing but the link".
"summary": one sentence. If you could not get at the video, say so and answer "unsure"; do not guess.
'@

function Get-VideoUrl([string] $Id) { "https://www.youtube.com/watch?v=$Id" }

function New-JudgeRequest {
    param([string] $Provider, [string] $Model, [string] $Url, [string] $Key)

    if ($Provider -eq 'Gemini') {
        return @{
            Uri     = "https://generativelanguage.googleapis.com/v1beta/models/$($Model):generateContent"
            Headers = @{ 'x-goog-api-key' = $Key }
            Body    = @{
                contents         = @(@{ parts = @(@{ file_data = @{ file_uri = $Url } }, @{ text = $Question }) })
                generationConfig = @{ responseMimeType = 'application/json' }
            }
        }
    }

    @{
        Uri     = 'https://api.x.ai/v1/responses'
        Headers = @{ Authorization = "Bearer $Key" }
        Body    = @{
            model = $Model
            input = @(@{ role = 'user'; content = "$Question`nThe video: $Url" })
            tools = @(@{ type = 'web_search' })
        }
    }
}

function Get-ReplyText {
    param([string] $Provider, $Response)

    if ($Provider -eq 'Gemini') {
        return (@($Response.candidates)[0].content.parts.text) -join ''
    }

    (@($Response.output | Where-Object type -eq 'message').content |
        Where-Object type -eq 'output_text').text -join ''
}

function ConvertFrom-Verdict([string] $Text) {
    $start = $Text.IndexOf('{')
    $end = $Text.LastIndexOf('}')
    if ($start -lt 0 -or $end -le $start) { throw "The reply held no JSON object: $Text" }
    $verdict = $Text.Substring($start, $end - $start + 1) | ConvertFrom-Json
    if ($verdict.cult -notin 'yes', 'no', 'unsure') { throw "The reply's cult answer was '$($verdict.cult)'." }
    [pscustomobject]@{
        cult    = $verdict.cult
        groups  = (@($verdict.groups | ForEach-Object { "$($_.english) ($($_.japanese))" }) -join '; ')
        basis   = $verdict.basis
        summary = $verdict.summary
    }
}

function Get-AgentSecret([string] $Name) {
    $line = dotnet user-secrets list --id cultpodcasts-agent | Where-Object { $_ -like "$Name = *" }
    if (-not $line) {
        throw "No $Name. Set it with: dotnet user-secrets set $Name <key> --id cultpodcasts-agent"
    }
    $line.Substring("$Name = ".Length)
}

function Invoke-Comparison {
    $videos = @(Import-Csv $VideoList -Encoding utf8)
    if ($Limit -gt 0) { $videos = @($videos | Select-Object -First $Limit) }
    $models = @{ Gemini = $GeminiModel; Grok = $GrokModel }
    $secretNames = @{ Gemini = 'GeminiApiKey'; Grok = 'XaiApiKey' }

    if ($DryRun) {
        foreach ($name in $Provider) {
            $request = New-JudgeRequest $name $models[$name] (Get-VideoUrl $videos[0].id) '<key>'
            "$name ($($models[$name])): POST $($request.Uri)"
            $request.Body | ConvertTo-Json -Depth 10
        }
        "$($videos.Count) videos; nothing was sent."
        return
    }

    $keys = @{}
    foreach ($name in $Provider) { $keys[$name] = Get-AgentSecret $secretNames[$name] }

    $null = New-Item -ItemType Directory -Force $OutDir
    $file = Join-Path $OutDir 'results.csv'
    $rows = @(if (Test-Path $file) { Import-Csv $file -Encoding utf8 })

    foreach ($video in $videos) {
        foreach ($name in $Provider) {
            $same = { $_.id -eq $video.id -and $_.provider -eq $name -and $_.model -eq $models[$name] }
            if ($rows | Where-Object $same | Where-Object { -not $_.error }) { continue }

            Write-Host "$name $($video.id)"
            $row = [ordered]@{
                id = $video.id; url = (Get-VideoUrl $video.id); title = $video.title
                provider = $name; model = $models[$name]
                cult = ''; groups = ''; basis = ''; summary = ''; error = ''; correct = ''
            }
            try {
                $request = New-JudgeRequest $name $models[$name] $row.url $keys[$name]
                $response = Invoke-RestMethod -Method Post -Uri $request.Uri -Headers $request.Headers `
                    -ContentType 'application/json; charset=utf-8' -TimeoutSec 900 `
                    -Body ($request.Body | ConvertTo-Json -Depth 10)
                $verdict = ConvertFrom-Verdict (Get-ReplyText $name $response)
                foreach ($field in 'cult', 'groups', 'basis', 'summary') { $row[$field] = $verdict.$field }
            }
            catch {
                $row.error = "$($_.Exception.Message) $($_.ErrorDetails.Message)".Trim()
                Write-Warning $row.error
            }
            # A retried video replaces its failed row. Saved after each answer, so a stopped run keeps what it has.
            $rows = @($rows | Where-Object { -not (& { $_ = $args[0]; & $same } $_) }) + [pscustomobject]$row
            $rows | Export-Csv $file -NoTypeInformation -Encoding utf8BOM
        }
    }

    "Answers are in $file. Put yes or no in the 'correct' column."
}

# Dot-sourcing loads the functions for tests without calling anything.
if ($MyInvocation.InvocationName -ne '.') { Invoke-Comparison }
