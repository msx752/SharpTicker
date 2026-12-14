import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

// A stand-in for the SignalR connection. It records what BaseHub asks of it and lets the test play the
// part of the library: report the connection state and run the reconnect callback.
const fake = vi.hoisted(() => {
  const connection = {
    state: 'Connected' as string,
    invoke: vi.fn().mockResolvedValue(undefined),
    start: vi.fn().mockResolvedValue(undefined),
    stop: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(),
    onreconnected: vi.fn(),
  }
  // The URL each connection was built with: it carries the credentials (access_token), as WebSockets send no headers.
  const urls: string[] = []
  return { connection, urls }
})

vi.mock('@microsoft/signalr', () => {
  class HubConnectionBuilder {
    withUrl(url: string) {
      fake.urls.push(url)
      return this
    }
    withAutomaticReconnect() {
      return this
    }
    configureLogging() {
      return this
    }
    build() {
      return fake.connection
    }
  }
  return {
    HubConnectionBuilder,
    HttpTransportType: { WebSockets: 1 },
    LogLevel: { Information: 2 },
    HubConnectionState: {
      Connected: 'Connected',
      Disconnected: 'Disconnected',
      Connecting: 'Connecting',
      Reconnecting: 'Reconnecting',
    },
  }
})

vi.mock('@/utilities/pathResolver', () => ({
  getBasePath: () => '/',
  getBackendUrl: () => '',
}))

import BaseHub from '@/hub/base/baseHub'

const joinCalls = () =>
  fake.connection.invoke.mock.calls.filter((call) => call[0] === 'JoinGroup').map((call) => call[1])

const runReconnectCallback = () => {
  const callback = fake.connection.onreconnected.mock.calls[0][0] as () => void
  callback()
}

describe('BaseHub group membership', () => {
  beforeEach(() => {
    fake.connection.state = 'Connected'
    fake.connection.invoke.mockClear()
    fake.connection.start.mockReset().mockResolvedValue(undefined)
    fake.connection.onreconnected.mockClear()
  })

  it('asks the library to tell it about reconnects', () => {
    new BaseHub()

    expect(fake.connection.onreconnected).toHaveBeenCalledOnce()
  })

  it('joins the groups again when the connection comes back', async () => {
    const hub = new BaseHub()
    await hub.joinGroup('cron-1')
    await hub.joinGroup('cron-2')
    fake.connection.invoke.mockClear()

    runReconnectCallback()

    await vi.waitFor(() => expect(joinCalls()).toEqual(['cron-1', 'cron-2']))
  })

  it('does not rejoin a group after it was left', async () => {
    const hub = new BaseHub()
    await hub.joinGroup('cron-1')
    await hub.leaveGroup('cron-1')
    fake.connection.invoke.mockClear()

    runReconnectCallback()
    await Promise.resolve()

    expect(joinCalls()).toEqual([])
  })

  it('joins a group asked for before the connection started once it has started', async () => {
    fake.connection.state = 'Disconnected'
    const hub = new BaseHub()
    await hub.joinGroup('cron-1')
    expect(joinCalls()).toEqual([])

    fake.connection.start.mockImplementationOnce(async () => {
      fake.connection.state = 'Connected'
    })
    await hub.startConnectionAsync()

    expect(joinCalls()).toEqual(['cron-1'])
  })

  it('resolves joinGroup only after the server call finished', async () => {
    const hub = new BaseHub()
    let release!: () => void
    fake.connection.invoke.mockReturnValueOnce(new Promise<void>((resolve) => (release = resolve)))

    let joined = false
    const joining = hub.joinGroup('cron-1').then(() => (joined = true))
    await Promise.resolve()
    expect(joined).toBe(false)

    release()
    await joining
    expect(joined).toBe(true)
  })
})

// The server reads the credentials of the hub from the access_token query parameter (AuthService) and drops a
// connection that brings none. The mode is the one the server sends (window.SharpTickerConfig.auth.mode); the
// credentials are the ones the sign-in stored.
describe('BaseHub credentials', () => {
  const signedIn = (mode: string, stored: Record<string, string>) => {
    vi.stubGlobal('window', { SharpTickerConfig: { auth: { mode } } })
    vi.stubGlobal('localStorage', { getItem: (key: string) => stored[key] ?? null })
  }

  const lastUrl = () => fake.urls[fake.urls.length - 1]

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('sends the API key in API key mode', () => {
    signedIn('apikey', { sharpticker_api_key: 'short1' })

    new BaseHub()

    expect(lastUrl()).toBe(`/ticker-notification-hub?access_token=${encodeURIComponent('Bearer:short1')}`)
  })

  it('sends the Basic credentials in Basic mode', () => {
    signedIn('basic', { sharpticker_basic_auth: 'dXNlcjpwYXNz' })

    new BaseHub()

    expect(lastUrl()).toBe(`/ticker-notification-hub?access_token=${encodeURIComponent('dXNlcjpwYXNz')}`)
  })

  it('sends nothing when no key is stored', () => {
    signedIn('apikey', {})

    new BaseHub()

    expect(lastUrl()).toBe('/ticker-notification-hub')
  })
})
