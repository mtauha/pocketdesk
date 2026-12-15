import { describe, expect, it } from 'vitest'
import { detectOS, platform, platformFor } from './platform'

const IPHONE = 'Mozilla/5.0 (iPhone; CPU iPhone OS 26_2 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.2 Mobile/15E148 Safari/604.1'
const PIXEL = 'Mozilla/5.0 (Linux; Android 16; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36'
const SAMSUNG = 'Mozilla/5.0 (Linux; Android 15; SM-S928B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/28.0 Chrome/130.0.0.0 Mobile Safari/537.36'
const FIREFOX = 'Mozilla/5.0 (Android 15; Mobile; rv:146.0) Gecko/146.0 Firefox/146.0'

describe('detectOS', () => {
  it('finds Android in Chrome, Samsung Internet and Firefox user agents', () => {
    expect(detectOS(PIXEL)).toBe('android')
    expect(detectOS(SAMSUNG)).toBe('android')
    expect(detectOS(FIREFOX)).toBe('android')
  })

  it('treats an iPhone, and anything unknown, as iOS', () => {
    expect(detectOS(IPHONE)).toBe('ios')
    expect(detectOS('')).toBe('ios')
  })

  it('prefers User-Agent Client Hints when the browser has them', () => {
    expect(detectOS(IPHONE, { platform: 'Android' })).toBe('android')
    expect(detectOS(PIXEL, { platform: 'iOS' })).toBe('ios')
    expect(detectOS(PIXEL, {})).toBe('android')
  })
})

describe('platformFor', () => {
  it('words Android with fingerprint and its own install and settings steps', () => {
    const android = platformFor('android')
    expect(android.unlock).toBe('fingerprint')
    expect(android.phone).toBe('phone')
    expect(android.installSteps[0]).toContain('Add to Home screen')
    expect(android.notificationsOff).toContain('Settings › Apps › Connector')
  })

  it('words iOS with Face ID', () => {
    const ios = platformFor('ios')
    expect(ios.unlock).toBe('Face ID')
    expect(ios.phone).toBe('iPhone')
    expect(ios.installSteps[0]).toContain('Add to Home Screen')
  })

  it('runs as iOS in tests, so screen tests keep their iPhone wording', () => {
    expect(platform.os).toBe('ios')
  })
})
