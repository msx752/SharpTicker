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
  // What each connection was built with: the URL and the options, which can hold the access token factory.
  const built: { url: string; options?: { accessTokenFactory?: () => string | Promise<string> } }[] = []
  return { connection, built }
})

vi.mock('@microsoft/signalr', () => {
  class HubConnectionBuilder {
    withUrl(url: string, options?: { accessTokenFactory?: () => string | Promise<string> }) {
      fake.built.push({ url, options })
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

  // The URL the WebSocket request goes to when the connection starts now. In a browser the library adds the value of
  // accessTokenFactory, read at that moment, as access_token (WebSocketTransport); no value, no parameter.
  const urlWhenStarting = async () => {
    const { url, options } = fake.built[fake.built.length - 1]
    const token = options?.accessTokenFactory ? await options.accessTokenFactory() : ''
    return token ? `${url}${url.includes('?') ? '&' : '?'}access_token=${encodeURIComponent(token)}` : url
  }

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('sends the API key in API key mode', async () => {
    signedIn('apikey', { sharpticker_api_key: 'short1' })

    new BaseHub()

    expect(await urlWhenStarting()).toBe(`/ticker-notification-hub?access_token=${encodeURIComponent('Bearer:short1')}`)
  })

  it('sends the Basic credentials in Basic mode', async () => {
    signedIn('basic', { sharpticker_basic_auth: 'dXNlcjpwYXNz' })

    new BaseHub()

    expect(await urlWhenStarting()).toBe(`/ticker-notification-hub?access_token=${encodeURIComponent('dXNlcjpwYXNz')}`)
  })

  it('sends nothing when no key is stored', async () => {
    signedIn('apikey', {})

    new BaseHub()

    expect(await urlWhenStarting()).toBe('/ticker-notification-hub')
  })

  // The hub is built when the app loads; signing in on the page comes later and stores the key then.
  it('sends the key stored after the hub was built', async () => {
    const stored: Record<string, string> = {}
    signedIn('apikey', stored)
    new BaseHub()

    stored.sharpticker_api_key = 'short1'

    expect(await urlWhenStarting()).toBe(`/ticker-notification-hub?access_token=${encodeURIComponent('Bearer:short1')}`)
  })
})
