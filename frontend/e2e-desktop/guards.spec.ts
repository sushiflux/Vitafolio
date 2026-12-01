// The safety rules of the suite itself (support/guards.ts). They start no program and open no window.
import { expect, test } from '@playwright/test'
import { dataFolderProblems, focusProblem, isInside, isLoopback, MARKER_FILE, windowProblems } from './support/guards'
import type { DataFolderFacts } from './support/guards'
import type { ForegroundWindow, TopLevelWindow } from './support/probe'

const facts: DataFolderFacts = {
  localAppData: 'C:\\Users\\someone\\AppData\\Local',
  temp: 'C:\\Users\\someone\\AppData\\Local\\Temp',
  product: 'Vitafolio',
  companies: ['SushiFlux', 'SushiFlux Develop', 'SushiFlux Development'],
  markerPresent: true,
}
const safe = 'C:\\Users\\someone\\AppData\\Local\\Temp\\cv-e2e-desktop\\t-abc123\\data'

test.describe('data folder guard', () => {
  test('a fresh folder made by the suite in the temp folder is safe', () => {
    expect(dataFolderProblems(safe, facts)).toEqual([])
    // Spelling does not matter: slashes, case, a trailing separator
    expect(dataFolderProblems('c:/users/SOMEONE/appdata/local/temp/cv-e2e-desktop/t-abc123/data/', facts)).toEqual([])
  })

  test('the real data folder, under any company name of the program, is refused', () => {
    for (const company of facts.companies) {
      const real = `C:\\Users\\someone\\AppData\\Local\\${company}\\Vitafolio`
      expect(dataFolderProblems(real, facts), real).not.toEqual([])
      expect(dataFolderProblems(`${real}\\backups`, facts), `${real}\\backups`).not.toEqual([])
      // A folder that contains the real one is as bad: the program would work in the middle of it
      expect(dataFolderProblems(`C:\\Users\\someone\\AppData\\Local\\${company}`, facts), company).not.toEqual([])
    }
    // The folder of the installer (the old place of the data)
    expect(dataFolderProblems('C:\\Users\\someone\\AppData\\Local\\Vitafolio', facts)).not.toEqual([])
    expect(dataFolderProblems('C:\\Users\\someone\\AppData\\Local\\vitafolio\\data', facts)).not.toEqual([])
  })

  test('anything under %LOCALAPPDATA% outside its Temp folder is refused, and so is the temp folder itself', () => {
    expect(dataFolderProblems('C:\\Users\\someone\\AppData\\Local\\SomethingElse\\data', facts)).not.toEqual([])
    expect(dataFolderProblems('C:\\Users\\someone\\AppData\\Local\\Temp2\\data', facts)).not.toEqual([])
    expect(dataFolderProblems(facts.temp, facts)).not.toEqual([])
    // TEMP pointed at the company folder of the real data: everything below it is refused
    const moved = { ...facts, temp: 'C:\\Users\\someone\\AppData\\Local\\SushiFlux' }
    expect(dataFolderProblems('C:\\Users\\someone\\AppData\\Local\\SushiFlux\\cv-e2e-desktop\\t-1\\data', moved)).not.toEqual([])
  })

  test('a folder outside the temp folder, a relative path and a folder without the marker are refused', () => {
    expect(dataFolderProblems('D:\\data', facts)).not.toEqual([])
    expect(dataFolderProblems('data', facts)).not.toEqual([])
    expect(dataFolderProblems(safe, { ...facts, markerPresent: false }).join(' ')).toContain(MARKER_FILE)
    // A folder whose name merely starts like the temp folder is not inside it
    expect(isInside('C:\\Temp2\\x', 'C:\\Temp')).toBe(false)
    expect(isInside('C:\\Temp\\x', 'C:\\Temp')).toBe(true)
    expect(isInside('C:\\Temp', 'C:\\Temp')).toBe(false)
  })

  test('without %LOCALAPPDATA% the folder must still be inside the temp folder', () => {
    expect(dataFolderProblems(safe, { ...facts, localAppData: '' })).toEqual([])
    expect(dataFolderProblems('D:\\data', { ...facts, localAppData: '' })).not.toEqual([])
  })
})

const inactive: TopLevelWindow = {
  hwnd: '1234',
  className: 'WindowsForms10.Window.8.app',
  noActivate: true,
  toolWindow: true,
  hasOwner: false,
  taskbarButton: false,
  minimized: false,
  onPrimaryMonitor: false,
  left: 100,
  top: 100,
  right: 1380,
  bottom: 920,
}

test.describe('window guard', () => {
  test('an inactive, visible window on the second monitor is accepted', () => {
    expect(windowProblems([inactive])).toEqual([])
  })

  test('each way a window could take the focus or disturb the owner is named', () => {
    expect(windowProblems([])).toEqual(['the program has no visible window'])
    expect(windowProblems([{ ...inactive, noActivate: false }]).join(' ')).toContain('can be activated')
    expect(windowProblems([{ ...inactive, taskbarButton: true }]).join(' ')).toContain('taskbar button')
    expect(windowProblems([{ ...inactive, minimized: true }]).join(' ')).toContain('minimised')
    expect(windowProblems([{ ...inactive, onPrimaryMonitor: true }]).join(' ')).toContain('primary monitor')
    // One bad window among good ones is enough
    expect(windowProblems([inactive, { ...inactive, hwnd: '99', noActivate: false }])).toHaveLength(1)
  })
})

const was: ForegroundWindow = { hwnd: '500', pid: 4000, className: 'ConsoleWindowClass', title: 'Terminal' }

test.describe('focus guard', () => {
  test('the same foreground window is fine', () => {
    expect(focusProblem(was, { ...was }, new Set([77]), false)).toBeNull()
  })

  test('the program (or a process it started) in the foreground is always a violation', () => {
    const program = { hwnd: '900', pid: 77, className: 'WindowsForms10.Window.8.app', title: 'Vitafolio' }
    expect(focusProblem(was, program, new Set([77]), false)).toContain('the program took the focus')
    expect(focusProblem(was, program, new Set([77]), true)).toContain('the program took the focus')
    expect(focusProblem(was, { ...program, pid: 78 }, new Set([77, 78]), true)).toContain('the program took the focus')
  })

  test('another window coming to the front is reported unless the run allows it', () => {
    const other = { hwnd: '700', pid: 5000, className: 'Chrome_WidgetWin_1', title: 'Browser' }
    expect(focusProblem(was, other, new Set([77]), false)).toContain('changed from')
    expect(focusProblem(was, other, new Set([77]), true)).toBeNull()
  })
})

test('only the loopback addresses count as loopback', () => {
  expect(isLoopback('127.0.0.1')).toBe(true)
  expect(isLoopback('::1')).toBe(true)
  expect(isLoopback('0.0.0.0')).toBe(false)
  expect(isLoopback('::')).toBe(false)
  expect(isLoopback('192.168.1.5')).toBe(false)
})
