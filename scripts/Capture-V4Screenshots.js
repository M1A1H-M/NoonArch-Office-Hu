const fs = require('fs')
const path = require('path')
const { chromium } = require('D:/Folder accessed by AI/GPT/ClickUp/New App/node_modules/playwright')

const baseUrl = process.env.OFFICEPILOT_CAPTURE_URL || 'http://127.0.0.1:5295'
const root = path.resolve(__dirname, '..')
const pdfPath = path.join(root, 'release', 'NoonArch-Office-Hub-win-x64', 'wwwroot', 'sample-data', 'Land Boundaries.pdf')
const docs = path.join(root, 'docs')

async function main() {
  const browser = await chromium.launch({ headless: true })
  const context = await browser.newContext({ viewport: { width: 1600, height: 1050 }, deviceScaleFactor: 1 })
  try {
    let response = await context.request.post(`${baseUrl}/api/auth/setup`, {
      data: { username: 'judge-admin', password: `Judge-${Date.now()}-OfficePilot!` },
    })
    if (!response.ok()) throw new Error(`Administrator setup failed: ${response.status()}`)

    response = await context.request.post(`${baseUrl}/api/intakes`, {
      multipart: {
        source: 'NoonArch Office Hub judge screenshot',
        externalId: `screenshot-${Date.now()}`,
        clientName: 'Riyadh Development Company',
        contactName: 'Sara Ahmed',
        contactEmail: 'sara@example.com',
        contactPhone: '+966 55 010 2026',
        projectName: 'Al Narjis Family Villa',
        projectType: 'Residential villa',
        location: 'Al Narjis, Riyadh',
        services: 'Architectural design,Authority drawings',
        landAreaSquareMeters: '600',
        basementFloors: '1',
        groundFloors: '1',
        nonTypicalFloors: '1',
        typicalFloors: '2',
        contractDurationWorkingDays: '75',
        notes: 'Synthetic Build Week judge demonstration',
        drawing: { name: 'Land Boundaries.pdf', mimeType: 'application/pdf', buffer: fs.readFileSync(pdfPath) },
      },
    })
    if (!response.ok()) throw new Error(`Intake creation failed: ${response.status()} ${await response.text()}`)
    const created = await response.json()
    const id = created.intake.id

    let intake
    for (let attempt = 0; attempt < 120; attempt += 1) {
      await new Promise(resolve => setTimeout(resolve, 250))
      const current = await context.request.get(`${baseUrl}/api/intakes/${id}`)
      intake = await current.json()
      if (['Completed', 'Failed', 'AwaitingApproval', 'NeedsInformation'].includes(intake.status)) break
    }
    if (intake.status !== 'Completed') throw new Error(`Workflow ended as ${intake.status}`)

    const page = await context.newPage()
    await page.goto(baseUrl, { waitUntil: 'networkidle' })
    await page.getByText('Al Narjis Family Villa').first().waitFor()
    await page.screenshot({ path: path.join(docs, 'NoonArch-Office-Hub-Dashboard.png'), fullPage: true })
    await page.getByText('Al Narjis Family Villa').first().click()
    await page.getByText('Official project reference').waitFor()
    await page.screenshot({ path: path.join(docs, 'NoonArch-Office-Hub-Project.png'), fullPage: true })
    process.stdout.write(JSON.stringify({ status: intake.status, dashboard: 'NoonArch-Office-Hub-Dashboard.png', project: 'NoonArch-Office-Hub-Project.png' }))
  } finally {
    await context.close()
    await browser.close()
  }
}

main().catch(error => {
  process.stderr.write(error.stack || String(error))
  process.exitCode = 1
})
