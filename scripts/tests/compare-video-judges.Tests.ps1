BeforeAll {
    $script:script = Join-Path $PSScriptRoot '../video-judges/Compare-VideoJudges.ps1'
    . $script:script
}

Describe 'Compare-VideoJudges' {
    It 'gives Gemini the link as video input and the question, never the title' {
        $url = Get-VideoUrl ([guid]::NewGuid().ToString('N'))
        $request = New-JudgeRequest 'Gemini' 'a-model' $url 'a-key'

        $parts = $request.Body.contents[0].parts
        $parts[0].file_data.file_uri | Should -Be $url
        $parts[1].text | Should -Be $Question
        $request.Uri | Should -BeLike '*/models/a-model:generateContent'
    }

    It 'gives Grok the link as text with web search' {
        $url = Get-VideoUrl ([guid]::NewGuid().ToString('N'))
        $request = New-JudgeRequest 'Grok' 'a-model' $url 'a-key'

        $request.Body.input[0].content | Should -BeLike "*$url"
        $request.Body.tools[0].type | Should -Be 'web_search'
        $request.Body.model | Should -Be 'a-model'
    }

    It 'lists 20 or more distinct videos' {
        $ids = (Import-Csv (Join-Path $PSScriptRoot '../video-judges/videos.csv') -Encoding utf8).id

        @($ids | Sort-Object -Unique -CaseSensitive).Count | Should -BeGreaterOrEqual 20
        @($ids | Sort-Object -Unique -CaseSensitive).Count | Should -Be $ids.Count
    }

    It 'keeps what a model said, and refuses a reply without a yes, no or unsure' {
        $verdict = ConvertFrom-Verdict '```json
{"cult":"yes","groups":[{"english":"A","japanese":"B"}],"basis":"c","summary":"d"}
```'

        $verdict.cult | Should -Be 'yes'
        $verdict.groups | Should -Be 'A (B)'
        { ConvertFrom-Verdict '{"cult":"maybe"}' } | Should -Throw
        { ConvertFrom-Verdict 'no json here' } | Should -Throw
    }

    It 'asks again only for a video that failed, and replaces its failed row' {
        $out = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $list = Join-Path $TestDrive 'videos.csv'
        "id,title`nfirst,a`nsecond,b" | Set-Content $list -Encoding utf8
        $script:asked = @()
        Mock Get-AgentSecret { 'a-key' }
        Mock Invoke-RestMethod {
            $script:asked += $Body
            if ($Body -like '*v=second*' -and $script:asked.Count -le 2) { throw 'busy' }
            @{ candidates = @(@{ content = @{ parts = @(@{ text = '{"cult":"no","groups":[]}' }) } }) }
        }

        foreach ($run in 1..2) {
            $null = & { $VideoList = $list; $OutDir = $out; $Provider = @('Gemini'); Invoke-Comparison }
        }

        $script:asked.Count | Should -Be 3
        $rows = @(Import-Csv (Join-Path $out 'results.csv') -Encoding utf8)
        $rows.Count | Should -Be 2
        @($rows | Where-Object error).Count | Should -Be 0
    }

    It 'sends nothing and needs no key on a dry run' {
        Mock Get-AgentSecret { throw 'no key should be read' }
        Mock Invoke-RestMethod { throw 'nothing should be sent' }

        $printed = & { $DryRun = $true; Invoke-Comparison }

        $printed[-1] | Should -BeLike '*nothing was sent*'
    }
}
