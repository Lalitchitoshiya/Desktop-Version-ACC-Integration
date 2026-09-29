# Local-only import worker. APS credentials never enter Ruby.
require 'net/http'
require 'json'
require 'digest'
require_relative 'typed_import'
class CCTechImportWorker
  def initialize(http, token, request_id, owner, app, root)
    @http=http; @token=token; @base="/desktop/v1/retrievals/#{request_id}"
    @owner=owner; @app=app; @root=root; @request_id=request_id
    @prepared={}; @attempted={}
  end
  def request(path, body=nil, limit=65536)
    req=body.nil? ? Net::HTTP::Get.new(@base+path) : Net::HTTP::Post.new(@base+path)
    req['Authorization']="Bearer #{@token}"; req['X-Client-Instance']=@owner
    unless body.nil?
      req['Content-Type']='application/json'; req.body=JSON.generate(body)
    end
    bytes=''.b
    @http.request(req) do |response|
      raise "Desktop import request failed (HTTP #{response.code})." unless response.code.to_i==200
      response.read_body do |chunk|
        raise 'Desktop import payload exceeds its limit.' if bytes.bytesize+chunk.bytesize>limit
        bytes << chunk
      end
    end
    bytes
  end
  def job
    body=request('/import-job')
    # Older desktop builds return an empty HTTP 200 while no job exists.
    # Only this read-only poll permits an empty response; claims remain strict.
    return nil if body.strip.empty?
    current=JSON.parse(body)
    raise 'Desktop returned an invalid import-job response.' unless current.nil? || (current.is_a?(Hash) && current['jobId'].is_a?(String) && current['state'].is_a?(String))
    current
  rescue JSON::ParserError
    raise 'Desktop returned malformed JSON for import-job. No new import was authorized.'
  end
  def tick
    current=job
    return nil unless current
    id=current.fetch('jobId')
    if current['state']=='Preflighting' && !@prepared[id]
      blockers=[]; plan_json=nil; source=nil
      begin
        plan_json=request("/import-plan/#{id}",nil,32*1024*1024)
        source=request("/import-source/#{id}",nil,64*1024*1024)
        raise 'Plan checksum changed' unless Digest::SHA256.hexdigest(plan_json).upcase==current['planHash']
        raise 'Source checksum changed' unless Digest::SHA256.hexdigest(source).upcase==current['sourceHash']
        CCTechTypedImport.validate_plan!(JSON.parse(plan_json),source,@app,current['target'])
      rescue StandardError => e
        blockers = e.is_a?(CCTechTypedImport::CompatibilityError) ? e.blockers.map { |b| b[0,512] } : [e.message.to_s[0,512]]
      end
      report={'jobId'=>id,'planHash'=>current['planHash'],'sourceHash'=>current['sourceHash'],
        'target'=>CCTechTargetInspection.snapshot(@app),'blockers'=>blockers}
      omitted=0
      while JSON.generate(report).bytesize>62000 && !blockers.empty?
        blockers.pop; omitted+=1
      end
      blockers << "#{omitted} additional compatibility diagnostics omitted to fit the report; import remains blocked." if omitted>0
      request('/import-preflight',report)
      @prepared[id]=[plan_json,source,CCTechTypedImport.schema_hash(@app.current_network,JSON.parse(plan_json))] if blockers.empty?
      return 'Blocked' unless blockers.empty?
    elsif current['state']=='Confirmed' && !@attempted[id]
      @attempted[id]=true # Never replay an ambiguous claim or transaction.
      payload=@prepared[id]
      raise 'Preflight data unavailable. No import attempted.' unless payload
      claim_id=nil
      claim=lambda do |plan_hash,source_hash,target|
        answer=JSON.parse(request('/import-claim',{'jobId'=>id,'planHash'=>plan_hash,
          'sourceHash'=>source_hash,'target'=>CCTechTargetInspection.snapshot(@app)}))
        claim_id=answer['claimId'] if answer['execute']==true
        !claim_id.nil?
      end
      cancelled=lambda do
        begin
          latest=job
          !latest || latest['jobId']!=id || latest['cancelRequested']==true ||
            !['Confirmed','Claimed'].include?(latest['state'])
        rescue StandardError
          true # Lost desktop connection must prevent commit.
        end
      end
      begin
        result=CCTechTypedImport.run(payload[0],payload[1],@app,current['target'],claim,cancelled,payload[2])
      rescue StandardError => e
        raise unless claim_id
        result={'state'=>'OutcomeUnknown','message'=>'Import interrupted after claim. Do not retry; inspect the target.'}
      end
      result['jobId']=id; result['claimId']=claim_id
      # Keep exact result before transport: a failed response must never rerun writes.
      path=File.join(@root,"import-result-#{@request_id}.json")
      File.open(path+'.partial','wb') { |f| f.write(JSON.generate(result)); f.flush; f.fsync }
      File.rename(path+'.partial',path)
      delivered=false
      3.times do
        begin
          request('/import-result',result); delivered=true; break
        rescue IOError,SystemCallError,Timeout::Error
          sleep 0.5
        end
      end
      raise "Import result could not be delivered. Inspect #{path}; do not retry import." unless delivered
      puts "LOAD FROM ACC: #{result['state']}. #{result['rows'] || 0} verified rows. #{result['message']}"
      return result['state']
    end
    ['Committed','RolledBack','FailedBeforeWrite','OutcomeUnknown','Cancelled','Blocked'].include?(current['state']) ? current['state'] : nil
  end
end
