import { expect, test } from '@playwright/test';

test('offline telemetry uses recording-first SDR transport, actual tuning and persistent controls', async ({page})=>{
  test.setTimeout(60000);
  let recordingId='', state='Running', startRequest: Record<string, unknown> | undefined;
  let starts=0, playbackScans=0;
  let attemptId='45c2beacb26844488714d093126d78be';
  await page.route('**/api/v1/telemetry-replay/**',async route=>{
    const url=new URL(route.request().url());
    const path=url.pathname.replace('/api/v1/telemetry-replay','');
    if(path.startsWith('/recordings/')){
      recordingId=path.split('/').pop()??'';
      return route.fulfill({json:{receivedBytes:url.searchParams.get('total'),complete:true}});
    }
    if(path==='/inspect') return route.fulfill({json:{input:route.request().postDataJSON(),sampleCount:'48000',sampleRate:48000,metadataJson:'{}'}});
    if(path==='/spectrum') {
      if(route.request().postDataJSON().rows===64) throw new Error('Playback must not re-read source IQ');
      return route.fulfill({json:{sampleRate:48000,fftSize:64,rows:Array.from({length:8},(_,i)=>({
      firstSample:String(i*6000),endSample:String((i+1)*6000),dbfs:Array.from({length:64},(_,x)=>x===24?-35:-95)
    }))}});
    }
    const job=()=>({attemptId,sessionId:'session',recordingId,state,sampleRate:48000,firstSample:String(startRequest?.firstSample??0),endSample:'48000',samplesConsumed:'24000',satellite:'UNNE-1B'});
    if(path==='/start'){starts++;attemptId=starts.toString(16).padStart(32,'0');state='Running';startRequest=route.request().postDataJSON();return route.fulfill({json:job()});}
    if(path.endsWith('/control/pause')){state='Paused';return route.fulfill({json:job()});}
    if(path.endsWith('/control/resume')){state='Running';return route.fulfill({json:job()});}
    if(path.endsWith('/control/stop')){state='Cancelled';return route.fulfill({json:job()});}
    if(path.endsWith('/results')&&url.searchParams.get('stream')==='spectrum'){
      playbackScans++;
      return route.fulfill({json:{lines:url.searchParams.get('cursor')==='0'?[JSON.stringify({
        firstSample:23000,endSample:24024,bins:Buffer.alloc(1024,85).toString('base64')
      })]:[],nextCursor:'1'}});
    }
    if(path.endsWith('/results'))return route.fulfill({json:{lines:url.searchParams.get('stream')==='frames'&&url.searchParams.get('cursor')==='0'?
      [JSON.stringify({recordingSeconds:0.5,framing:'HADES',crcValid:true,hex:'0102',snrDb:12.5,cfoHz:2.5,fields:[{name:'Test field',value:'123'}]})]:[],nextCursor:'1'}});
    return route.fulfill({json:job()});
  });
  await page.route(/\/api\/v1\/catalog\/satellites\?/,route=>route.fulfill({json:[{
    satelliteId:'test-fo29',norad:24278,name:'FO-29',transmitters:[{id:'test-tlm',description:'Test telemetry fixture',link:{downlinkLowHz:435795000},telemetry:{source:'Test fixture',modulation:'BPSK',framing:'AX25G3RUH',baud:1200}},{id:'test-tlm2',description:'Second telemetry fixture',link:{downlinkLowHz:435800000},telemetry:{source:'Test fixture',modulation:'FSK',framing:'AX25G3RUH',baud:9600}}]
  }]}));
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('Language / 语言').selectOption('en');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button',{name:'SIGN IN'}).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  await page.getByRole('button',{name:'OFFLINE TELEMETRY',exact:true}).click();
  const replay=page.locator('.replay-workbench');
  const start=replay.getByRole('button',{name:'Start decoding',exact:true});
  await expect(start).toBeVisible();
  await expect(start).toBeDisabled();
  await expect(replay.getByLabel('Satellite',{exact:true}).locator('option').filter({hasText:'FO-29'})).toHaveCount(1);
  await replay.getByLabel('Satellite',{exact:true}).selectOption('24278');
  await expect(replay.getByLabel('Telemetry transmitter',{exact:true}).locator('option').filter({hasText:'Test telemetry fixture'})).toHaveCount(1);
  await expect(replay.getByLabel('Telemetry transmitter',{exact:true}).locator('option').filter({hasText:'Second telemetry fixture'})).toHaveCount(1);
  await replay.getByLabel('Telemetry transmitter',{exact:true}).selectOption('test-fo29:test-tlm2');
  await expect(replay.getByText(/FO-29 · 24278 · FSK \/ AX25G3RUH · 9600 Bd/)).toBeVisible();
  await replay.getByLabel('Satellite',{exact:true}).selectOption('101101');
  await expect(replay.getByLabel('Telemetry transmitter',{exact:true}).locator('option').filter({hasText:'Test telemetry fixture'})).toHaveCount(0);
  await expect(replay.locator('textarea')).toHaveCount(0);
  await replay.getByLabel('Open IQ recording').setInputFiles({name:'2026-11-18_UNNE-1B.iq.wav',mimeType:'audio/wav',buffer:Buffer.alloc(64)});
  await expect(start).toBeEnabled();
  await expect(replay.getByRole('checkbox',{name:'Automatic tuning'})).toBeChecked();
  await expect(replay.getByText(/UNNE-1B · 101101 · FSK \/ HADES · 200 Bd/)).toBeVisible();
  await test.step('Play immediately after importing a recognized WAV',async()=>{
    await replay.getByRole('button',{name:'Scan selected range'}).click();
    await expect(replay.getByRole('checkbox',{name:'Follow playback'})).not.toBeChecked();
    await start.click();
    await expect(replay.getByRole('checkbox',{name:'Follow playback'})).toBeChecked();
    await expect.poll(()=>starts).toBe(1);
    expect(startRequest?.autoTune).toBe(true);
    expect(startRequest?.speed).toBe(1);
    await expect.poll(()=>playbackScans).toBeGreaterThan(0);
    await expect(replay.getByLabel('Playback spectrum')).toBeVisible();
    expect(startRequest?.profile).toMatchObject({noradId:101101,framing:'HADES',baud:200});
    await expect(replay.getByRole('button',{name:'Stop',exact:true})).toBeEnabled();
    await replay.getByRole('button',{name:'Stop',exact:true}).click();
    await expect(start).toBeEnabled();
  });
  const waterfall=replay.getByLabel('Recording waterfall');
  await expect(waterfall).toBeVisible();
  const box=await waterfall.boundingBox();
  if(!box)throw new Error('Waterfall missing layout.');
  await waterfall.click({position:{x:box.width*.375,y:box.height*.5}});
  await expect(replay.getByRole('checkbox',{name:'Automatic tuning'})).not.toBeChecked();
  await start.click();
  await expect.poll(()=>starts).toBe(2);
  await expect.poll(()=>Number(startRequest?.offsetHz)).toBeCloseTo(-6000,-2);
  expect(startRequest?.autoTune).toBe(false);
  expect(startRequest?.profile).toMatchObject({noradId:101101,framing:'HADES',baud:200,input:'iq-cf32',kissPort:0,uploadSatnogs:false});
  await expect(replay.getByRole('button',{name:'Pause',exact:true})).toBeEnabled();
  await replay.getByRole('button',{name:'Pause',exact:true}).click();
  await expect(replay.getByRole('button',{name:'Resume',exact:true})).toBeEnabled();
  await replay.getByRole('button',{name:'Results',exact:true}).click();
  await expect(start).toBeVisible();
  await expect(replay.getByText('HADES',{exact:true})).toBeVisible();
  await replay.getByRole('button',{name:'0.50',exact:true}).click();
  await expect(replay.getByText('Test field')).toBeVisible();
  await expect(replay.getByLabel('Frame details')).toBeVisible();
  await expect(replay.getByLabel('Recording waterfall')).toBeVisible();
  await replay.getByRole('button',{name:'Raw frame',exact:true}).click();
  await expect(replay.getByLabel('HEX / ASCII')).toHaveValue(/01 02/);
  await replay.getByRole('button',{name:'Parsed fields',exact:true}).click();
  await replay.getByRole('button',{name:'Resume',exact:true}).click();
  const slider=replay.getByLabel('Decode start position',{exact:true});
  await expect(slider).toBeEnabled();
  await slider.press('Home');
  await slider.press('ArrowRight');
  await expect(replay.getByRole('button',{name:'Jump playback',exact:true})).toBeEnabled();
  await replay.getByRole('button',{name:'Jump playback',exact:true}).click();
  await expect.poll(()=>starts).toBe(3);
  expect(startRequest?.firstSample).toBe(480);
  expect(startRequest?.sessionId).toBe('session');
  expect(startRequest?.profile).toMatchObject({noradId:101101,framing:'HADES',baud:200});
  await expect(replay.getByRole('button',{name:'Stop',exact:true})).toBeEnabled();
  await replay.getByRole('button',{name:'Stop',exact:true}).click();
  await expect(replay.getByRole('button',{name:'Stop',exact:true})).toBeDisabled();
  await replay.getByRole('button',{name:'Advanced',exact:true}).click();
  await expect(start).toBeVisible();
  await expect(replay.getByLabel('Format',{exact:true})).toBeVisible();
  await expect(replay.locator('textarea')).toHaveCount(0);
  await replay.getByText('Historical Doppler',{exact:true}).click();
  await replay.getByRole('checkbox',{name:'Enable historical Doppler'}).check();
  await expect(replay.getByLabel('Carrier Hz',{exact:true})).toBeVisible();
  await replay.getByRole('button',{name:'Analysis tools',exact:true}).click();
  await expect(replay.getByText('Segmented recording session',{exact:false})).toBeVisible();
  await expect(replay.locator('textarea')).toHaveCount(0);
});
